package com.dexium.engine;

import android.annotation.SuppressLint;
import android.os.Build;
import android.os.IBinder;

import java.lang.reflect.Method;

/**
 * Turns the phone's own panel off (and back on) while the session keeps running, like DeX did:
 * the phone stays awake and DeX keeps working on the PC.
 */
@SuppressLint({"PrivateApi", "DiscouragedPrivateApi", "BlockedPrivateApi", "SoonBlockedPrivateApi"})
final class PowerControl {
    private static final int POWER_MODE_OFF = 0, POWER_MODE_NORMAL = 2;
    private static Class<?> displayControl;

    private PowerControl() {}

    static boolean setPhoneScreen(boolean on) {
        if (Build.VERSION.SDK_INT >= 35 && requestDisplayPower(on)) return true;
        boolean any = false;
        try {
            Class<?> sc = Class.forName("android.view.SurfaceControl");
            Method setMode = sc.getMethod("setDisplayPowerMode", IBinder.class, int.class);
            for (IBinder token : physicalDisplayTokens()) {
                setMode.invoke(null, token, on ? POWER_MODE_NORMAL : POWER_MODE_OFF);
                any = true;
            }
        } catch (Throwable t) {
            Ln.w("cannot change the phone's screen power", t);
        }
        return any;
    }

    private static boolean requestDisplayPower(boolean on) {
        try {
            Class<?> sm = Class.forName("android.os.ServiceManager");
            IBinder binder = (IBinder) sm.getMethod("getService", String.class).invoke(null, "display");
            Object dm = Class.forName("android.hardware.display.IDisplayManager$Stub").getMethod("asInterface", IBinder.class).invoke(null, binder);
            Method m = dm.getClass().getMethod("requestDisplayPower", int.class, boolean.class);
            Object r = m.invoke(dm, 0, on);
            return !(r instanceof Boolean) || (Boolean) r;
        } catch (Throwable t) {
            return false;
        }
    }

    private static IBinder[] physicalDisplayTokens() throws Exception {
        if (Build.VERSION.SDK_INT >= 34) {
            Class<?> dc = loadDisplayControl();
            long[] ids = (long[]) dc.getMethod("getPhysicalDisplayIds").invoke(null);
            IBinder[] tokens = new IBinder[ids.length];
            Method get = dc.getMethod("getPhysicalDisplayToken", long.class);
            for (int i = 0; i < ids.length; i++) tokens[i] = (IBinder) get.invoke(null, ids[i]);
            return tokens;
        }
        Class<?> sc = Class.forName("android.view.SurfaceControl");
        long[] ids = (long[]) sc.getMethod("getPhysicalDisplayIds").invoke(null);
        IBinder[] tokens = new IBinder[ids.length];
        Method get = sc.getMethod("getPhysicalDisplayToken", long.class);
        for (int i = 0; i < ids.length; i++) tokens[i] = (IBinder) get.invoke(null, ids[i]);
        return tokens;
    }

    // Android 14 moved the physical display APIs into services.jar.
    private static synchronized Class<?> loadDisplayControl() throws Exception {
        if (displayControl != null) return displayControl;
        Class<?> factory = Class.forName("com.android.internal.os.ClassLoaderFactory");
        Method create = factory.getDeclaredMethod("createClassLoader", String.class, String.class, String.class, ClassLoader.class,
                int.class, boolean.class, String.class);
        ClassLoader loader = (ClassLoader) create.invoke(null, "/system/framework/services.jar", null, null,
                ClassLoader.getSystemClassLoader(), 0, true, null);
        Class<?> dc = loader.loadClass("com.android.server.display.DisplayControl");
        Method loadLibrary = Runtime.class.getDeclaredMethod("loadLibrary0", Class.class, String.class);
        loadLibrary.setAccessible(true);
        loadLibrary.invoke(Runtime.getRuntime(), dc, "android_servers");
        displayControl = dc;
        return dc;
    }
}
