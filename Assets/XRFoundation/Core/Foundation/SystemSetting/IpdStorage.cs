using System;
using System.Globalization;
using System.IO;
using UnityEngine;

namespace Singray.Foundation
{
    internal enum IpdSaveResult { None, Shared, AppOnly, Failed }

    // The vendor owns the shared file. Only inspect its IPD field, never replace the file.
    internal static class IpdStorage
    {
        private const string LocalKey = "Singray.IPD.LocalUm";
        private const string Field = "gGlassIpd2";
        private const int MaxConfigBytes = 65536;
        internal static string DirectoryPath = "/sdcard/xv";
        internal static bool UsingAppValue { get; private set; }

        private static bool Valid(int um) => um >= 55000 && um <= 75000;

        private static bool HasSharedAccess()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                using (var version = new AndroidJavaClass("android.os.Build$VERSION"))
                    if (version.GetStatic<int>("SDK_INT") < 30) return true;
                using (var environment = new AndroidJavaClass("android.os.Environment"))
                    return environment.CallStatic<bool>("isExternalStorageManager");
            }
            catch (Exception error)
            {
                Debug.LogWarning("[DISPLAY] IPD storage check failed: " + error.Message);
            }
#endif
            return false;
        }

        // Run only on an explicit change. Opening another sample must not prompt for file access.
        internal static void Prepare()
        {
            bool access = HasSharedAccess();
            try
            {
                if (!Directory.Exists(DirectoryPath) && access)
                    Directory.CreateDirectory(DirectoryPath);
                Debug.Log($"[SYSTEM-SETTING] IPD storage allFiles={access} directory={Directory.Exists(DirectoryPath)}");
            }
            catch (Exception error)
            {
                Debug.LogWarning("[SYSTEM-SETTING] IPD storage directory unavailable: " + error.Message);
            }
        }

        internal static int ParseShared(TextReader reader)
        {
            int value = 0;
            string line;
            while ((line = reader.ReadLine()) != null)
            {
                int equals = line.IndexOf('=');
                if (equals < 0 || line.Substring(0, equals).Trim() != Field) continue;
                if (value != 0 || !int.TryParse(line.Substring(equals + 1).Trim(), NumberStyles.None,
                        CultureInfo.InvariantCulture, out value) || !Valid(value)) return 0;
            }
            return value;
        }

        private static int ReadShared()
        {
            try
            {
                using (var file = File.Open(Path.Combine(DirectoryPath, "xvxrapi_config.txt"),
                    FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    if (file.Length <= 0 || file.Length > MaxConfigBytes) return 0;
                    using (var reader = new StreamReader(file)) return ParseShared(reader);
                }
            }
            catch (FileNotFoundException) { return 0; }
            catch (DirectoryNotFoundException) { return 0; }
            catch (Exception error)
            {
                Debug.LogWarning("[DISPLAY] IPD storage read failed: " + error.Message);
                return 0;
            }
        }

        // Persist before the delayed getter check so an immediate exit does not lose the change.
        internal static IpdSaveResult VerifyOrSave(int target)
        {
            if (!Valid(target)) return IpdSaveResult.Failed;
            int shared = ReadShared();
            bool matched = shared == target;
            UsingAppValue = false;
            try
            {
                if (matched)
                {
                    if (PlayerPrefs.HasKey(LocalKey))
                    {
                        PlayerPrefs.DeleteKey(LocalKey);
                        PlayerPrefs.Save();
                    }
                    Debug.Log($"[SYSTEM-SETTING] IPD storage scope=shared verified=true gGlassIpd2={shared}");
                    return IpdSaveResult.Shared;
                }
                PlayerPrefs.SetInt(LocalKey, target);
                PlayerPrefs.Save();
                UsingAppValue = true;
                Debug.LogWarning($"[SYSTEM-SETTING] IPD storage shared save not verified. App only. targetUm={target} fileUm={shared}");
                return IpdSaveResult.AppOnly;
            }
            catch (Exception error)
            {
                Debug.LogWarning("[SYSTEM-SETTING] IPD storage app preference failed: " + error.Message);
                return matched ? IpdSaveResult.Shared : IpdSaveResult.Failed;
            }
        }

        internal static int SelectStartup(int native, out string source)
        {
            source = "native";
            UsingAppValue = false;
#if UNITY_ANDROID && !UNITY_EDITOR
            int shared = ReadShared();
            int local = 0;
            try { local = PlayerPrefs.GetInt(LocalKey, 0); }
            catch (Exception error) { Debug.LogWarning("[DISPLAY] IPD storage app read failed: " + error.Message); }
            bool access = HasSharedAccess();
            Debug.Log($"[DISPLAY] IPD storage allFiles={access} fileUm={shared} appUm={local}");
            if (Valid(shared) && (access || !Valid(local)))
            {
                source = "shared";
                return shared;
            }
            if (Valid(local))
            {
                UsingAppValue = true;
                source = "app";
                return local;
            }
#endif
            return native;
        }
    }
}
