package com.dexium.engine;

import android.annotation.SuppressLint;
import android.content.ClipData;
import android.content.IOnPrimaryClipChangedListener;
import android.os.IBinder;

import java.lang.reflect.Method;
import java.util.function.Consumer;

/**
 * Two-way clipboard: phone copies go to the PC, PC copies are set on the phone. Talks to the
 * clipboard service directly with the shell's identity (signatures differ between versions, so
 * methods are matched by name and their parameters filled by type).
 */
@SuppressLint({"PrivateApi", "DiscouragedPrivateApi", "BlockedPrivateApi", "SoonBlockedPrivateApi"})
final class ClipboardSync {
    private final Object service;
    private final Method get, set;
    private Method addListener, removeListener;
    private final Consumer<String> onPhoneCopy;
    private final IOnPrimaryClipChangedListener listener;
    private volatile String lastFromPc, lastSent;

    ClipboardSync(Consumer<String> onPhoneCopy) throws Exception {
        this.onPhoneCopy = onPhoneCopy;
        Class<?> sm = Class.forName("android.os.ServiceManager");
        IBinder binder = (IBinder) sm.getMethod("getService", String.class).invoke(null, "clipboard");
        service = Class.forName("android.content.IClipboard$Stub").getMethod("asInterface", IBinder.class).invoke(null, binder);
        Method g = null, s = null;
        for (Method m : service.getClass().getMethods()) {
            switch (m.getName()) {
                case "getPrimaryClip": if (g == null || m.getParameterCount() > g.getParameterCount()) g = m; break;
                case "setPrimaryClip": if (s == null || m.getParameterCount() > s.getParameterCount()) s = m; break;
                case "addPrimaryClipChangedListener": addListener = m; break;
                case "removePrimaryClipChangedListener": removeListener = m; break;
                default: break;
            }
        }
        if (g == null || s == null) throw new NoSuchMethodException("IClipboard methods");
        get = g;
        set = s;
        listener = new IOnPrimaryClipChangedListener.Stub() {
            @Override
            public void dispatchPrimaryClipChanged() {
                check();
            }
        };
    }

    /** Arguments by type: ClipData, then the package, attribution tag (null), user id and device id (0). */
    private static Object[] args(Method m, Object first) {
        Class<?>[] types = m.getParameterTypes();
        Object[] a = new Object[types.length];
        int strings = 0;
        for (int i = 0; i < types.length; i++) {
            Class<?> t = types[i];
            if (t == String.class) a[i] = strings++ == 0 ? FakeContext.PACKAGE_NAME : null;
            else if (t == int.class) a[i] = 0;
            else if (t == boolean.class) a[i] = false;
            else a[i] = first;  // ClipData or the listener
        }
        return a;
    }

    void start() {
        if (addListener == null) return;
        try {
            addListener.invoke(service, args(addListener, listener));
        } catch (Exception e) {
            Ln.w("cannot watch the clipboard", e);
        }
    }

    void stop() {
        if (removeListener == null) return;
        try {
            removeListener.invoke(service, args(removeListener, listener));
        } catch (Exception ignored) {
        }
    }

    String text() {
        try {
            ClipData clip = (ClipData) get.invoke(service, args(get, null));
            if (clip == null || clip.getItemCount() == 0) return null;
            CharSequence t = clip.getItemAt(0).getText();
            return t == null ? null : t.toString();
        } catch (Exception e) {
            return null;
        }
    }

    void setText(String text) {
        lastFromPc = text;
        try {
            set.invoke(service, args(set, ClipData.newPlainText("Dexium", text)));
        } catch (Exception e) {
            Ln.w("cannot set the clipboard", e);
        }
    }

    private void check() {
        String t = text();
        if (t == null || t.equals(lastFromPc) || t.equals(lastSent)) return;
        lastSent = t;
        onPhoneCopy.accept(t);
    }
}
