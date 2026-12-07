package com.dexium.engine;

import java.io.File;
import java.io.FileOutputStream;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.List;

/**
 * Temporarily changes system settings for the session and puts them back afterwards, even if
 * the engine is killed: the restore commands are written to a script that a detached watchdog
 * runs when this process disappears (and that the next session runs if it finds it).
 */
final class DesktopSettings {
    static final String RESTORE_FILE = "/data/local/tmp/dexium-restore.sh";

    private final List<String> restore = new ArrayList<>();

    /** Runs a restore script left behind by a session that was killed before it could clean up. */
    static void restoreLeftovers() {
        if (new File(RESTORE_FILE).exists()) {
            Ln.i("restoring settings from an earlier session");
            Shell.run("sh", RESTORE_FILE);
            new File(RESTORE_FILE).delete();
        }
    }

    void applyDesktopMode() {
        // Android desktop windowing on secondary displays, which One UI's DeX builds on.
        put("global", "enable_freeform_support", "1");
        put("global", "force_desktop_mode_on_external_displays", "1");
        put("global", "enable_non_resizable_multi_window", "1");
    }

    void keepAwake() {
        // The phone's own screen may be turned off during the session; don't let the timeout lock it.
        put("system", "screen_off_timeout", String.valueOf(24 * 60 * 60 * 1000));
    }

    void put(String namespace, String key, String value) {
        String old = Shell.run("settings", "get", namespace, key).output.trim();
        if (old.equals(value)) return;
        Shell.Result r = Shell.run("settings", "put", namespace, key, value);
        if (!r.ok()) {
            Ln.w("settings put " + namespace + " " + key + " failed: " + r.output);
            return;
        }
        restore.add(0, old.equals("null") || old.isEmpty()
                ? "settings delete " + namespace + " " + key
                : "settings put " + namespace + " " + key + " " + Shell.quote(old));
        persist();
    }

    /** Adds a command to run at the end of the session (e.g. to remove an overlay display). */
    void onRestore(String command) {
        restore.add(0, command);
        persist();
    }

    private void persist() {
        StringBuilder sb = new StringBuilder("#!/system/bin/sh\n");
        for (String c : restore) sb.append(c).append('\n');
        try (FileOutputStream out = new FileOutputStream(RESTORE_FILE)) {
            out.write(sb.toString().getBytes(StandardCharsets.UTF_8));
        } catch (Exception e) {
            Ln.w("cannot write " + RESTORE_FILE, e);
        }
    }

    /** Starts the watchdog that restores the settings if this process dies. */
    void startWatchdog() {
        int pid = android.os.Process.myPid();
        Shell.spawnDetached("while kill -0 " + pid + " 2>/dev/null; do sleep 1; done; "
                + "if [ -f " + RESTORE_FILE + " ]; then sh " + RESTORE_FILE + "; rm -f " + RESTORE_FILE + "; fi");
    }

    void restore() {
        for (String c : restore) Shell.run("sh", "-c", c);
        restore.clear();
        new File(RESTORE_FILE).delete();
    }
}
