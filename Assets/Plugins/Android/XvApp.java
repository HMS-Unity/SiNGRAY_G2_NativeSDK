package com.xv;


import android.app.Application;

import com.dongao.dlna.DLNALibrary;
import com.dongao.dlna.upnp.UpnpServiceBiz;

public class XvApp extends Application {

    @Override
    public void onCreate() {
        super.onCreate();
        DLNALibrary.getInstance().init(this);
    }


    @Override
    public void onTerminate() {
        UpnpServiceBiz.newInstance().closeUpnpService(this);
        super.onTerminate();
    }
}
