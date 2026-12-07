package com.dexium.engine;

import android.annotation.SuppressLint;
import android.app.Application;
import android.content.Context;
import android.content.ContextWrapper;
import android.content.pm.ApplicationInfo;
import android.os.Looper;

import java.lang.reflect.Constructor;
import java.lang.reflect.Field;

/**
 * The engine runs outside any app process (from app_process or as a Shizuku user service), so
 * framework code that expects an application context needs a little help: a main looper, an
 * ActivityThread, and an Application whose package is the shell's.
 */
@SuppressLint({"PrivateApi", "DiscouragedPrivateApi", "SoonBlockedPrivateApi", "BlockedPrivateApi"})
final class Workarounds {
    private static Class<?> activityThreadClass;
    private static Object activityThread;
    private static Context systemContext;

    private Workarounds() {}

    static synchronized void apply() {
        if (systemContext != null) return;
        if (Looper.getMainLooper() == null) {
            Looper.prepareMainLooper();
        }
        try {
            activityThreadClass = Class.forName("android.app.ActivityThread");
            activityThread = activityThreadClass.getMethod("currentActivityThread").invoke(null);
            if (activityThread == null) {
                Constructor<?> ctor = activityThreadClass.getDeclaredConstructor();
                ctor.setAccessible(true);
                activityThread = ctor.newInstance();
                Field current = activityThreadClass.getDeclaredField("sCurrentActivityThread");
                current.setAccessible(true);
                current.set(null, activityThread);
                Field systemThread = activityThreadClass.getDeclaredField("mSystemThread");
                systemThread.setAccessible(true);
                systemThread.setBoolean(activityThread, true);
            }
            systemContext = (Context) activityThreadClass.getDeclaredMethod("getSystemContext").invoke(activityThread);
        } catch (Throwable t) {
            Ln.e("cannot set up an ActivityThread", t);
        }
        fillAppInfo();
        fillAppContext();
    }

    static Context systemContext() {
        apply();
        return systemContext;
    }

    // ActivityThread.currentOpPackageName() must say "com.android.shell" for AudioRecord on Android 11.
    private static void fillAppInfo() {
        try {
            Field bound = activityThreadClass.getDeclaredField("mBoundApplication");
            bound.setAccessible(true);
            if (bound.get(activityThread) != null) return;
            Class<?> appBindDataClass = Class.forName("android.app.ActivityThread$AppBindData");
            Constructor<?> ctor = appBindDataClass.getDeclaredConstructor();
            ctor.setAccessible(true);
            Object data = ctor.newInstance();
            ApplicationInfo info = new ApplicationInfo();
            info.packageName = FakeContext.PACKAGE_NAME;
            Field appInfo = appBindDataClass.getDeclaredField("appInfo");
            appInfo.setAccessible(true);
            appInfo.set(data, info);
            bound.set(activityThread, data);
        } catch (Throwable t) {
            Ln.w("could not fill app info", t);
        }
    }

    private static void fillAppContext() {
        try {
            Field initial = activityThreadClass.getDeclaredField("mInitialApplication");
            initial.setAccessible(true);
            if (initial.get(activityThread) != null) return;
            Application app = new Application();
            Field base = ContextWrapper.class.getDeclaredField("mBase");
            base.setAccessible(true);
            base.set(app, FakeContext.get());
            initial.set(activityThread, app);
        } catch (Throwable t) {
            Ln.w("could not fill app context", t);
        }
    }
}
