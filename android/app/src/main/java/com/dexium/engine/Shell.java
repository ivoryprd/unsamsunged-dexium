package com.dexium.engine;

import java.io.ByteArrayOutputStream;
import java.io.InputStream;
import java.util.concurrent.TimeUnit;

/** Runs shell commands (the engine has shell privileges, so `settings`, `am`, `dumpsys` work). */
final class Shell {
    private Shell() {}

    static final class Result {
        final int code;
        final String output;

        Result(int code, String output) {
            this.code = code;
            this.output = output;
        }

        boolean ok() {
            return code == 0;
        }
    }

    static Result run(String... cmd) {
        try {
            Process p = new ProcessBuilder(cmd).redirectErrorStream(true).start();
            p.getOutputStream().close();
            ByteArrayOutputStream out = new ByteArrayOutputStream();
            try (InputStream in = p.getInputStream()) {
                byte[] buf = new byte[8192];
                int n;
                while ((n = in.read(buf)) > 0) out.write(buf, 0, n);
            }
            if (!p.waitFor(15, TimeUnit.SECONDS)) {
                p.destroy();
                return new Result(-1, out.toString());
            }
            return new Result(p.exitValue(), out.toString());
        } catch (Exception e) {
            return new Result(-1, String.valueOf(e));
        }
    }

    static String sh(String script) {
        return run("sh", "-c", script).output.trim();
    }

    /** Starts a command that keeps running after this process exits. */
    static void spawnDetached(String script) {
        for (String[] cmd : new String[][] {{"setsid", "sh", "-c", script}, {"nohup", "sh", "-c", script}, {"sh", "-c", script}}) {
            try {
                Process p = new ProcessBuilder(cmd).redirectErrorStream(true).start();
                p.getOutputStream().close();
                p.getInputStream().close();
                return;
            } catch (Exception ignored) {
            }
        }
    }

    static String quote(String s) {
        return "'" + s.replace("'", "'\\''") + "'";
    }
}
