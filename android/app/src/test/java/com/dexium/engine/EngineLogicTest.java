package com.dexium.engine;

import static org.junit.Assert.assertArrayEquals;
import static org.junit.Assert.assertEquals;
import static org.junit.Assert.assertFalse;
import static org.junit.Assert.assertTrue;

import com.dexium.protocol.Protocol;
import com.dexium.protocol.RecordChannel;
import com.dexium.protocol.Wire;

import org.junit.Test;

import java.io.ByteArrayInputStream;
import java.io.ByteArrayOutputStream;
import java.io.IOException;
import java.io.OutputStream;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.List;
import java.util.concurrent.CountDownLatch;

public class EngineLogicTest {

    /** An output stream that blocks until released, standing in for a congested network. */
    static final class GatedStream extends OutputStream {
        final CountDownLatch gate = new CountDownLatch(1);
        final ByteArrayOutputStream data = new ByteArrayOutputStream();

        @Override
        public void write(int b) throws IOException {
            write(new byte[] {(byte) b}, 0, 1);
        }

        @Override
        public void write(byte[] b, int off, int len) throws IOException {
            try {
                gate.await();
            } catch (InterruptedException e) {
                throw new IOException(e);
            }
            synchronized (data) {
                data.write(b, off, len);
            }
        }

        List<byte[]> records() throws IOException {
            byte[] all;
            synchronized (data) {
                all = data.toByteArray();
            }
            RecordChannel ch = new RecordChannel(new ByteArrayInputStream(all), new ByteArrayOutputStream());
            List<byte[]> out = new ArrayList<>();
            try {
                while (true) out.add(ch.read());
            } catch (IOException end) {
                return out;
            }
        }
    }

    static final class FakeRate implements VideoStreamer.RateControl {
        final List<Integer> bitrates = new ArrayList<>();
        int keyframes;

        @Override
        public synchronized void setBitrate(int bps) {
            bitrates.add(bps);
        }

        @Override
        public synchronized void requestKeyframe() {
            keyframes++;
        }
    }

    private static int packetFlags(byte[] rec) throws IOException {
        Wire.Reader r = new Wire.Reader(rec);
        if (r.u8() != Protocol.MEDIA_PACKET) return -1;
        return r.u8();
    }

    private static byte[] frame(int i) {
        return new byte[] {0, 0, 0, 1, (byte) i};
    }

    @Test
    public void backlogIsDroppedUpToTheLatestKeyframe() throws Exception {
        GatedStream out = new GatedStream();
        VideoStreamer s = new VideoStreamer(new RecordChannel(new ByteArrayInputStream(new byte[0]), out));
        FakeRate rate = new FakeRate();
        s.setEncoder(rate, 20_000_000);
        s.sendConfig(Protocol.CODEC_H264, 1920, 1080);
        s.sendPacket(Protocol.PACKET_FLAG_CONFIG, 0, frame(100), 5);
        s.sendPacket(Protocol.PACKET_FLAG_KEY, 1, frame(0), 5);
        for (int i = 1; i <= 20; i++) s.sendPacket(0, i, frame(i), 5);
        s.sendPacket(Protocol.PACKET_FLAG_KEY, 30, frame(30), 5);
        s.sendPacket(0, 31, frame(31), 5);
        Thread.sleep(400);  // everything is now older than the backlog limit
        out.gate.countDown();
        Thread.sleep(300);
        s.stop();

        List<byte[]> recs = out.records();
        int packets = 0;
        boolean sawLastKey = false;
        for (byte[] rec : recs) {
            int flags = packetFlags(rec);
            if (flags < 0) continue;
            packets++;
            Wire.Reader r = new Wire.Reader(rec);
            r.u8();
            r.u8();
            long pts = r.u64();
            if (pts == 30) sawLastKey = true;
        }
        assertTrue("the newest keyframe survives", sawLastKey);
        assertTrue("most of the backlog was dropped (" + packets + " packets sent)", packets <= 5);
        assertEquals(Protocol.MEDIA_CONFIG, new Wire.Reader(recs.get(0)).u8());
        assertFalse("bitrate was lowered", rate.bitrates.isEmpty());
        assertTrue(rate.bitrates.get(0) < 20_000_000);
    }

    @Test
    public void withoutAKeyframeInTheBacklogItAsksForOneAndSkipsDeltaFrames() throws Exception {
        GatedStream out = new GatedStream();
        VideoStreamer s = new VideoStreamer(new RecordChannel(new ByteArrayInputStream(new byte[0]), out));
        FakeRate rate = new FakeRate();
        s.setEncoder(rate, 10_000_000);
        s.sendConfig(Protocol.CODEC_H264, 1280, 720);  // blocks the sender on the gate
        Thread.sleep(50);
        for (int i = 1; i <= 10; i++) s.sendPacket(0, i, frame(i), 5);
        Thread.sleep(400);
        out.gate.countDown();
        Thread.sleep(200);
        s.sendPacket(0, 50, frame(50), 5);                       // still waiting for a keyframe: dropped
        s.sendPacket(Protocol.PACKET_FLAG_KEY, 51, frame(51), 5);  // resumes here
        s.sendPacket(0, 52, frame(52), 5);
        Thread.sleep(200);
        s.stop();

        assertEquals(1, rate.keyframes);
        List<Long> sent = new ArrayList<>();
        for (byte[] rec : out.records()) {
            if (packetFlags(rec) < 0) continue;
            Wire.Reader r = new Wire.Reader(rec);
            r.u8();
            r.u8();
            sent.add(r.u64());
        }
        assertEquals(List.of(51L, 52L), sent);
    }

    @Test
    public void opusHeadIsUnwrappedFromAndroidsCodecConfig() {
        byte[] head = new byte[19];
        System.arraycopy("OpusHead".getBytes(StandardCharsets.US_ASCII), 0, head, 0, 8);
        head[8] = 1;
        head[9] = 2;
        ByteArrayOutputStream csd = new ByteArrayOutputStream();
        csd.writeBytes("AOPUSHDR".getBytes(StandardCharsets.US_ASCII));
        csd.writeBytes(new byte[] {19, 0, 0, 0, 0, 0, 0, 0});
        csd.writeBytes(head);
        csd.writeBytes("AOPUSDLY".getBytes(StandardCharsets.US_ASCII));
        csd.writeBytes(new byte[16]);
        assertArrayEquals(head, AudioCapture.opusHead(csd.toByteArray()));
        assertArrayEquals(head, AudioCapture.opusHead(head));
    }

    @Test
    public void settingsParseAndBitrateScales() {
        EngineConfig c = new EngineConfig();
        c.set("resolution", "2560x1440");
        c.set("maxFps", "120");
        c.set("audio", "false");
        c.set("dpi", "not a number");
        assertEquals("2560x1440", c.resolution);
        assertEquals(120, c.maxFps);
        assertFalse(c.audio);
        assertEquals(0, c.dpi);
        int hd = c.defaultBitrate(1920, 1080), uhd = c.defaultBitrate(3840, 2160);
        assertTrue(uhd > hd);
        c.bitrateMbps = 8;
        assertEquals(8_000_000, c.defaultBitrate(3840, 2160));
    }

    @Test
    public void hidUsagesMapToKeycodes() {
        assertEquals(android.view.KeyEvent.KEYCODE_A, KeyMap.keyboard(0x04));
        assertEquals(android.view.KeyEvent.KEYCODE_0, KeyMap.keyboard(0x27));
        assertEquals(android.view.KeyEvent.KEYCODE_F12, KeyMap.keyboard(0x45));
        assertEquals(android.view.KeyEvent.KEYCODE_META_LEFT, KeyMap.keyboard(0xE3));
        assertEquals(android.view.KeyEvent.KEYCODE_MEDIA_PLAY_PAUSE, KeyMap.consumer(0xCD));
        int meta = KeyMap.metaState(0x01 | 0x02);
        assertTrue((meta & android.view.KeyEvent.META_CTRL_ON) != 0);
        assertTrue((meta & android.view.KeyEvent.META_SHIFT_ON) != 0);
    }
}
