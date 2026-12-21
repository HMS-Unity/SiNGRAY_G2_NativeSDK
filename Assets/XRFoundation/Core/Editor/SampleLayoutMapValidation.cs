using System;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using TMPro;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace Singray.Foundation
{
    public static class SampleLayoutMapValidation
    {
        private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic;
        private const BindingFlags Static = BindingFlags.Static | BindingFlags.NonPublic;
        private const string Output = "Builds/SampleLayoutMapValidation";
        private static int checks;
        public static void Run()
        {
            checks = 0;
            Directory.CreateDirectory(Output);
            ValidateMapReset();
            ValidateMapIndex();

            File.WriteAllText(Output + "/validation.txt", "PASS: " + checks +
                " checks. Map reset: nonblocking, serialized, new pose required, failure/exception/timeout, scene exit. " +
                "Map index creation, overwrite and write failure. " +
                "Native SLAM recovery requires G2 verification.\n");
            Debug.Log("Sample layout/map validation PASSED: " + checks + " checks.");
        }
        private static object Invoke(object target, string name, params object[] args) =>
            target.GetType().GetMethod(name, Instance).Invoke(target, args);
        private static void Require(bool value, string message)
        { checks++; if (!value) throw new InvalidOperationException(message); }
        // Batch tests run synchronously. Pump the captured Unity-thread continuations.
        private sealed class ResetContext : SynchronizationContext
        {
            private readonly System.Collections.Concurrent.ConcurrentQueue<Action> callbacks =
                new System.Collections.Concurrent.ConcurrentQueue<Action>();
            public override void Post(SendOrPostCallback callback, object state) =>
                callbacks.Enqueue(() => callback(state));
            public bool Drain(Task task) => SpinWait.SpinUntil(() =>
            {
                while (callbacks.TryDequeue(out var callback)) callback();
                return task.IsCompleted;
            }, 3000);
        }

        private static void ValidateMapIndex()
        {
            var root = new GameObject("Map index validation");
            root.SetActive(false);
            string name = Guid.NewGuid().ToString("N") + ".txt";
            string path = Path.Combine(Output, name);
            try
            {
                var demo = root.AddComponent<SampleScenes.SpatialMapDemo>();
                demo.WriteText(Output, name, "[{}]");
                Require(File.ReadAllText(path) == "[{}]", "Map index creation failed.");
                demo.WriteText(Output, name, "[]");
                Require(File.ReadAllText(path) == "[]", "Map index overwrite failed.");
                bool failed = false;
                try { demo.WriteText(path, name, "[]"); }
                catch (IOException) { failed = true; }
                Require(failed, "Map index write failure was hidden.");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(root);
                File.Delete(path);
            }
        }

        private static void ValidateMapReset()
        {
            Type type = typeof(XvSpatialMapManager);
            FieldInfo Ready = type.GetField("readyNative", Static), Reset = type.GetField("resetNative", Static),
                Pose = type.GetField("poseTimestamp", Static), TaskField = type.GetField("nativeResetTask", Static);
            object oldReady = Ready.GetValue(null), oldReset = Reset.GetValue(null), oldPose = Pose.GetValue(null), oldTask = TaskField.GetValue(null);
            var root = new GameObject("Map reset validation"); root.SetActive(false);
            var manager = root.AddComponent<XvSpatialMapManager>();
            var otherRoot = new GameObject("Other map scene"); otherRoot.SetActive(false);
            var other = otherRoot.AddComponent<XvSpatialMapManager>();
            var release = new ManualResetEventSlim(false);
            var entered = new ManualResetEventSlim(false);
            var previousContext = SynchronizationContext.Current;
            var context = new ResetContext();
            var pauseField = type.GetField("setPosePaused", Static);
            var oldPause = pauseField.GetValue(null);
            int mainThread = Thread.CurrentThread.ManagedThreadId;
            int pauses = 0, resumes = 0;
            bool paused = false, isolated = false;
            int calls = 0;
            long timestamp = 100;
            bool Busy() => (bool)type.GetProperty("IsResetting", Instance).GetValue(manager);
            Task<bool> Current() => (Task<bool>)TaskField.GetValue(null);
            void Finish() { Require(context.Drain(Current()), "Mock reset worker did not finish."); Invoke(manager, "PollReset"); }
            try
            {
                SynchronizationContext.SetSynchronizationContext(context);
                pauseField.SetValue(null, (Action<bool>)(value =>
                {
                    Require(Thread.CurrentThread.ManagedThreadId == mainThread, "Renderer call left main thread.");
                    Require(paused != value, "Unbalanced renderer pause.");
                    paused = value;
                    if (value) pauses++; else resumes++;
                }));
                Ready.SetValue(null, (Func<bool>)(() => true));
                Pose.SetValue(null, (Func<long>)(() => timestamp));
                Reset.SetValue(null, (Func<bool>)(() =>
                {
                    isolated = paused && Thread.CurrentThread.ManagedThreadId != mainThread;
                    Interlocked.Increment(ref calls); entered.Set(); release.Wait(); return true;
                }));
                manager.StartSlamMap();
                Require(entered.Wait(2000) && Busy() && !Current().IsCompleted, "Reset did not return while native work was blocked.");
                Require(isolated && paused, "Reset ran without renderer isolation.");
                manager.StartSlamMap(); other.StartSlamMap();
                Require(calls == 1, "Concurrent map resets were submitted.");
                Require(manager.SaveSlamMap() == null, "Save was accepted while reset was pending.");
                release.Set(); Finish();
                Require(!paused && resumes == 1, "Pose reads did not resume before fresh pose check.");
                Require(Busy(), "Old tracking pose was accepted after reset.");
                timestamp = 101; Invoke(manager, "PollReset");
                Require(!Busy(), "Fresh pose did not finish reset.");
                Debug.Log("Map validation: expected failure-path diagnostics follow.");
                Reset.SetValue(null, (Func<bool>)(() => false));
                manager.StartSlamMap(); Finish();
                Require(!Busy() && ((string)type.GetProperty("ResetStatus", Instance).GetValue(manager)).Contains("failed"), "Native reset failure was hidden.");
                Reset.SetValue(null, (Func<bool>)(() => { throw new InvalidOperationException("mock native reset failure"); }));
                manager.StartSlamMap(); Finish();
                Require(!Busy(), "Faulted reset left the manager permanently busy.");
                release.Reset(); entered.Reset();
                Reset.SetValue(null, (Func<bool>)(() => { Interlocked.Increment(ref calls); entered.Set(); release.Wait(); return true; }));
                manager.StartSlamMap(); Require(entered.Wait(2000), "Timeout worker did not start.");
                type.GetField("resetDeadline", Instance).SetValue(manager, -1f);
                Invoke(manager, "PollReset");
                Require(Busy() && (bool)type.GetField("resetTimedOut", Instance).GetValue(manager), "Timeout discarded an in-flight native reset.");
                int previousCalls = calls;
                Invoke(manager, "OnDisable");
                other.StartSlamMap();
                Require(calls == previousCalls, "Leaving a scene allowed overlapping native work.");
                release.Set();
                Require(paused, "Scene exit resumed a pending reset.");
                Require(context.Drain(Current()), "Pending reset did not drain on scene exit.");
                Require(!paused && pauses == 4 && resumes == pauses, "Renderer left suspended.");
                pauseField.SetValue(null, (Action<bool>)(_ => throw new InvalidOperationException("Mock renderer unavailable")));
                other.StartSlamMap();
                Require(context.Drain(Current()) && Current().IsFaulted && calls == previousCalls,
                    "Reset ran without the renderer pause API.");
                Invoke(other, "PollReset");
            }
            finally
            {
                release.Set();
                var current = Current(); if (current != null) context.Drain(current);
                SynchronizationContext.SetSynchronizationContext(previousContext);
                pauseField.SetValue(null, oldPause);
                Ready.SetValue(null, oldReady); Reset.SetValue(null, oldReset); Pose.SetValue(null, oldPose); TaskField.SetValue(null, oldTask);
                UnityEngine.Object.DestroyImmediate(root); UnityEngine.Object.DestroyImmediate(otherRoot);
                release.Dispose(); entered.Dispose();
            }
        }
    }
}
