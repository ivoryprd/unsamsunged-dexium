package com.dexium.engine;

import android.os.Build;
import android.os.Bundle;

import com.dexium.protocol.Crypto;
import com.dexium.protocol.Protocol;

import java.util.regex.Matcher;
import java.util.regex.Pattern;

/**
 * Everything the engine needs for one session. Built from the app's Bundle (wireless, via Shizuku)
 * or from the command line plus the app's settings provider (wired, started by the PC over adb).
 * Setting keys are shared with the app (com.dexium.app.Settings).
 */
public final class EngineConfig {
    // Connection
    public String host = "127.0.0.1";
    public int port = Protocol.DEFAULT_PORT;
    public int authMode = Protocol.AUTH_TOKEN;
    public byte[] psk;
    public byte[] phoneId = new byte[16];
    public String phoneName = Build.MODEL;
    public boolean encrypt = true;
    public boolean wired = false;

    // Settings
    public String resolution = "pc";    // "pc" = follow the PC window, or "WxH"
    public int dpi = 0;                 // 0 = PC's suggestion
    public int maxFps = 60;
    public String codec = "auto";       // auto | h264 | h265 | av1
    public int bitrateMbps = 0;         // 0 = automatic
    public boolean audio = true;
    public String audioCodec = "opus";  // opus | raw
    public String keyboard = "uhid";    // uhid | inject
    public boolean screenOff = true;
    public boolean desktopSettings = true;
    public String displayStrategy = "virtual";  // virtual | overlay
    public boolean systemDecorations = true;
    public String launcher = "";        // optional component to start on the display

    public static final String[] SETTING_KEYS = {"resolution", "dpi", "maxFps", "codec", "bitrateMbps", "audio", "audioCodec",
            "keyboard", "screenOff", "desktopSettings", "displayStrategy", "systemDecorations", "launcher"};

    /** Applies one setting from its string form; unknown keys and bad values are ignored. */
    public void set(String key, String value) {
        if (value == null) return;
        try {
            switch (key) {
                case "resolution": resolution = value; break;
                case "dpi": dpi = Integer.parseInt(value); break;
                case "maxFps": maxFps = Integer.parseInt(value); break;
                case "codec": codec = value; break;
                case "bitrateMbps": bitrateMbps = Integer.parseInt(value); break;
                case "audio": audio = Boolean.parseBoolean(value); break;
                case "audioCodec": audioCodec = value; break;
                case "keyboard": keyboard = value; break;
                case "screenOff": screenOff = Boolean.parseBoolean(value); break;
                case "desktopSettings": desktopSettings = Boolean.parseBoolean(value); break;
                case "displayStrategy": displayStrategy = value; break;
                case "systemDecorations": systemDecorations = Boolean.parseBoolean(value); break;
                case "launcher": launcher = value; break;
                default: break;
            }
        } catch (NumberFormatException e) {
            Ln.w("bad value for " + key + ": " + value);
        }
    }

    public static EngineConfig fromBundle(Bundle b) {
        EngineConfig c = new EngineConfig();
        c.host = b.getString("host", c.host);
        c.port = b.getInt("port", c.port);
        c.authMode = b.getInt("authMode", Protocol.AUTH_PAIRED);
        c.psk = b.getByteArray("psk");
        byte[] id = b.getByteArray("phoneId");
        if (id != null) c.phoneId = id;
        c.phoneName = b.getString("phoneName", c.phoneName);
        c.encrypt = b.getBoolean("encrypt", true);
        c.wired = b.getBoolean("wired", false);
        for (String k : SETTING_KEYS) c.set(k, b.getString(k));
        return c;
    }

    /** Command line used by the PC: --wired --host H --port P --token HEX [--no-encrypt] [--set key=value]... */
    public static EngineConfig fromArgs(String[] args) {
        EngineConfig c = new EngineConfig();
        c.encrypt = false;  // adb's USB link is local; the PC can ask for --encrypt
        loadAppSettings(c);
        for (int i = 0; i < args.length; i++) {
            switch (args[i]) {
                case "--wired": c.wired = true; break;
                case "--host": c.host = args[++i]; break;
                case "--port": c.port = Integer.parseInt(args[++i]); break;
                case "--token": c.psk = Crypto.unhex(args[++i]); c.authMode = Protocol.AUTH_TOKEN; break;
                case "--encrypt": c.encrypt = true; break;
                case "--no-encrypt": c.encrypt = false; break;
                case "--set": {
                    String kv = args[++i];
                    int eq = kv.indexOf('=');
                    if (eq > 0) c.set(kv.substring(0, eq), kv.substring(eq + 1));
                    break;
                }
                case "--verbose": Ln.toStderr = true; break;
                default: Ln.w("unknown option " + args[i]);
            }
        }
        if (c.phoneName == null || c.phoneName.isEmpty()) c.phoneName = Build.MODEL;
        return c;
    }

    /** Reads the app's settings through its exported provider (the shell user may query it). */
    private static void loadAppSettings(EngineConfig c) {
        Shell.Result r = Shell.run("content", "query", "--uri", "content://com.dexium.app.settings/engine");
        if (!r.ok()) {
            Ln.w("app settings unavailable, using defaults");
            return;
        }
        Pattern p = Pattern.compile("key=([^,]+), value=(.*)$");
        for (String line : r.output.split("\n")) {
            Matcher m = p.matcher(line.trim());
            if (!m.find()) continue;
            String key = m.group(1), value = m.group(2).trim();
            if (key.equals("phoneName")) c.phoneName = value;
            else if (key.equals("phoneId")) {
                try {
                    c.phoneId = Crypto.unhex(value);
                } catch (RuntimeException ignored) {
                }
            } else c.set(key, value);
        }
    }

    int defaultBitrate(int width, int height) {
        if (bitrateMbps > 0) return bitrateMbps * 1_000_000;
        double pixels = (double) width * height / (1920.0 * 1080.0);
        double scale = Math.max(0.5, Math.min(2.5, pixels));
        int base = wired ? 32 : 16;
        return (int) (base * scale * 1_000_000);
    }
}
