package com.dexium.engine;

import android.util.Log;

/** Logs to logcat and, when running from adb, to stderr (shown on the PC with --engine-output). */
final class Ln {
    private static final String TAG = "Dexium";
    static volatile boolean toStderr = false;

    private Ln() {}

    static void i(String msg) {
        Log.i(TAG, msg);
        if (toStderr) System.err.println("[dexium] " + msg);
    }

    static void w(String msg) {
        w(msg, null);
    }

    static void w(String msg, Throwable t) {
        Log.w(TAG, msg, t);
        if (toStderr) System.err.println("[dexium] WARN " + msg + (t != null ? ": " + t : ""));
    }

    static void e(String msg, Throwable t) {
        Log.e(TAG, msg, t);
        if (toStderr) {
            System.err.println("[dexium] ERROR " + msg + (t != null ? ": " + t : ""));
            if (t != null) t.printStackTrace();
        }
    }
}
