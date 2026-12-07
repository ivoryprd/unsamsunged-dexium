package com.dexium.engine;

import android.content.AttributionSource;
import android.content.Context;
import android.content.ContextWrapper;
import android.os.Build;
import android.os.Process;

/** A context that identifies as the shell package, the identity the engine actually runs with. */
final class FakeContext extends ContextWrapper {
    static final String PACKAGE_NAME = "com.android.shell";
    static final int SHELL_UID = 2000;

    private static FakeContext instance;

    static synchronized FakeContext get() {
        if (instance == null) instance = new FakeContext();
        return instance;
    }

    private FakeContext() {
        super(Workarounds.systemContext());
    }

    @Override
    public String getPackageName() {
        return PACKAGE_NAME;
    }

    @Override
    public String getOpPackageName() {
        return PACKAGE_NAME;
    }

    @Override
    public AttributionSource getAttributionSource() {
        if (Build.VERSION.SDK_INT < 31) return super.getAttributionSource();
        int uid = Process.myUid() == 0 ? 0 : SHELL_UID;
        return new AttributionSource.Builder(uid).setPackageName(PACKAGE_NAME).build();
    }

    @Override
    public int getDeviceId() {
        return 0;
    }

    @Override
    public Context getApplicationContext() {
        return this;
    }
}
