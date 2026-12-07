package com.dexium.engine;

import android.annotation.SuppressLint;
import android.content.Context;
import android.hardware.display.DisplayManager;
import android.hardware.display.VirtualDisplay;
import android.os.Build;
import android.view.Display;
import android.view.Surface;

import java.lang.reflect.Method;
import java.util.HashSet;
import java.util.Locale;
import java.util.Set;

/**
 * The display DeX runs on. Two strategies:
 * <ul>
 * <li><b>virtual</b> (default): a trusted public virtual display created with shell privileges.
 *   With desktop mode forced on external displays, One UI starts its desktop (DeX) on it.</li>
 * <li><b>overlay</b>: an "overlay display" (the developer option that simulates a secondary
 *   screen), mirrored into the encoder. Some One UI versions treat it more like a real monitor.</li>
 * </ul>
 */
@SuppressLint({"PrivateApi", "DiscouragedPrivateApi", "BlockedPrivateApi", "SoonBlockedPrivateApi", "WrongConstant"})
final class DisplayHost {
    // DisplayManager.VIRTUAL_DISPLAY_FLAG_* (several are hidden)
    private static final int PUBLIC = 1;
    private static final int OWN_CONTENT_ONLY = 1 << 3;
    private static final int SUPPORTS_TOUCH = 1 << 6;
    private static final int ROTATES_WITH_CONTENT = 1 << 7;
    private static final int DESTROY_CONTENT_ON_REMOVAL = 1 << 8;
    private static final int SHOULD_SHOW_SYSTEM_DECORATIONS = 1 << 9;
    private static final int TRUSTED = 1 << 10;
    private static final int OWN_DISPLAY_GROUP = 1 << 11;
    private static final int ALWAYS_UNLOCKED = 1 << 12;
    private static final int TOUCH_FEEDBACK_DISABLED = 1 << 13;
    private static final int OWN_FOCUS = 1 << 14;
    private static final int DEVICE_DISPLAY_GROUP = 1 << 15;

    static final String DEX_LAUNCHER = "com.sec.android.app.desktoplauncher";

    private final String strategy;
    private VirtualDisplay display;  // our display (virtual) or the mirror of the overlay display
    private int displayId = -1;      // where DeX runs and input goes
    private int width, height, dpi;

    private DisplayHost(String strategy) {
        this.strategy = strategy;
    }

    int id() { return displayId; }
    int width() { return width; }
    int height() { return height; }
    int dpi() { return dpi; }
    boolean canResize() { return strategy.equals("virtual"); }

    private static DisplayManager displayManager() throws Exception {
        // A DisplayManager bound to the shell identity rather than to an app.
        return DisplayManager.class.getDeclaredConstructor(Context.class).newInstance(FakeContext.get());
    }

    static DisplayHost create(EngineConfig cfg, DesktopSettings settings, int w, int h, int dpi, Surface surface) throws Exception {
        if (cfg.displayStrategy.equals("overlay")) {
            try {
                DisplayHost host = new DisplayHost("overlay");
                host.createOverlay(settings, w, h, dpi, surface);
                return host;
            } catch (Exception e) {
                Ln.w("overlay display failed, using a virtual display", e);
            }
        }
        DisplayHost host = new DisplayHost("virtual");
        host.createVirtual(cfg.systemDecorations, w, h, dpi, surface);
        return host;
    }

    private void createVirtual(boolean decorations, int w, int h, int dpi, Surface surface) throws Exception {
        int flags = PUBLIC | OWN_CONTENT_ONLY | SUPPORTS_TOUCH | ROTATES_WITH_CONTENT | DESTROY_CONTENT_ON_REMOVAL;
        if (decorations) flags |= SHOULD_SHOW_SYSTEM_DECORATIONS;
        if (Build.VERSION.SDK_INT >= 33) flags |= TRUSTED | OWN_DISPLAY_GROUP | ALWAYS_UNLOCKED | TOUCH_FEEDBACK_DISABLED;
        if (Build.VERSION.SDK_INT >= 34) flags |= OWN_FOCUS | DEVICE_DISPLAY_GROUP;
        display = displayManager().createVirtualDisplay("Dexium", w, h, dpi, surface, flags);
        if (display == null) throw new IllegalStateException("createVirtualDisplay returned null");
        displayId = display.getDisplay().getDisplayId();
        width = w;
        height = h;
        this.dpi = dpi;
        Ln.i("virtual display " + displayId + " " + w + "x" + h + " @" + dpi + " dpi");
    }

    private void createOverlay(DesktopSettings settings, int w, int h, int dpi, Surface surface) throws Exception {
        DisplayManager dm = displayManager();
        Set<Integer> before = new HashSet<>();
        for (Display d : dm.getDisplays()) before.add(d.getDisplayId());
        settings.put("global", "overlay_display_devices", String.format(Locale.ROOT, "%dx%d/%d", w, h, dpi));
        int found = -1;
        for (int i = 0; i < 50 && found < 0; i++) {
            Thread.sleep(100);
            for (Display d : dm.getDisplays()) {
                if (!before.contains(d.getDisplayId())) found = d.getDisplayId();
            }
        }
        if (found < 0) throw new IllegalStateException("the overlay display didn't appear");
        displayId = found;
        width = w;
        height = h;
        this.dpi = dpi;
        // Mirror it into the encoder (hidden static DisplayManager.createVirtualDisplay(name, w, h, displayIdToMirror, surface)).
        Method m = DisplayManager.class.getMethod("createVirtualDisplay", String.class, int.class, int.class, int.class, Surface.class);
        display = (VirtualDisplay) m.invoke(null, "Dexium mirror", w, h, found, surface);
        if (display == null) throw new IllegalStateException("cannot mirror the overlay display");
        Ln.i("overlay display " + displayId + " " + w + "x" + h + " @" + dpi + " dpi");
    }

    /** Switches to a new size and encoder surface (virtual strategy only). */
    void resize(int w, int h, int dpi, Surface surface) {
        display.setSurface(null);
        display.resize(w, h, dpi);
        display.setSurface(surface);
        width = w;
        height = h;
        this.dpi = dpi;
    }

    void setSurface(Surface surface) {
        display.setSurface(surface);
    }

    void release() {
        if (display != null) display.release();
        display = null;
    }

    /** Activities on our display, from dumpsys (one "Display #N" section). */
    String describeContents() {
        String out = Shell.run("dumpsys", "activity", "activities").output;
        int start = out.indexOf("Display #" + displayId + " ");
        if (start < 0) return "";
        int end = out.indexOf("Display #", start + 10);
        return end < 0 ? out.substring(start) : out.substring(start, end);
    }

    boolean dexRunning() {
        String s = describeContents();
        return s.contains(DEX_LAUNCHER) || s.toLowerCase(Locale.ROOT).contains("desktopmode");
    }

    boolean hasActivities() {
        return describeContents().contains("ActivityRecord");
    }

    /** Waits for the desktop to appear, starting a launcher on the display if none does. Returns true if DeX runs. */
    boolean waitForDesktop(String launcher) throws InterruptedException {
        for (int i = 0; i < 15; i++) {
            if (dexRunning()) return true;
            Thread.sleep(100);
        }
        if (!launcher.isEmpty()) {
            Shell.run("am", "start", "--display", String.valueOf(displayId), "-n", launcher);
        } else if (!hasActivities()) {
            String id = String.valueOf(displayId);
            boolean dexInstalled = Shell.run("pm", "path", DEX_LAUNCHER).output.contains("package:");
            if (dexInstalled) {
                Shell.run("am", "start", "--display", id, "-a", "android.intent.action.MAIN", "-c", "android.intent.category.HOME",
                        "-p", DEX_LAUNCHER);
            }
            Thread.sleep(500);
            if (!hasActivities()) {
                Shell.run("am", "start", "--display", id, "-a", "android.intent.action.MAIN", "-c",
                        "android.intent.category.SECONDARY_HOME");
            }
        }
        for (int i = 0; i < 20; i++) {
            if (dexRunning()) return true;
            Thread.sleep(100);
        }
        return false;
    }
}
