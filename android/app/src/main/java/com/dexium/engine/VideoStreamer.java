package com.dexium.engine;

import com.dexium.protocol.Protocol;
import com.dexium.protocol.RecordChannel;
import com.dexium.protocol.Wire;

import java.io.IOException;
import java.util.ArrayDeque;

/**
 * Sends encoded video to the PC from its own thread, and keeps latency low when the network
 * can't keep up: it lowers the encoder bitrate as soon as packets start waiting, and if a backlog
 * still builds up it discards it and restarts from a fresh keyframe instead of falling behind.
 */
final class VideoStreamer {
    interface RateControl {
        void setBitrate(int bps);
        void requestKeyframe();
    }

    private static final long SLOW_NS = 40_000_000L;     // a packet waited this long: reduce bitrate
    private static final long BACKLOG_NS = 250_000_000L; // this long: drop the backlog
    private static final long RECOVER_NS = 3_000_000_000L;

    private static final class Item {
        final byte[] record;
        final boolean key, config;
        final long queuedNs;

        Item(byte[] record, boolean key, boolean config) {
            this.record = record;
            this.key = key;
            this.config = config;
            this.queuedNs = System.nanoTime();
        }
    }

    private final RecordChannel channel;
    private final ArrayDeque<Item> queue = new ArrayDeque<>();
    private final Thread thread;
    private volatile boolean running = true;
    private volatile RateControl rate;
    private int targetBitrate, bitrate;
    private boolean waitForKey;
    private long lastDecreaseNs, lastSlowNs = System.nanoTime(), lastIncreaseNs;
    private long sentBytes;

    VideoStreamer(RecordChannel channel) {
        this.channel = channel;
        thread = new Thread(this::run, "video-send");
        thread.start();
    }

    /** Attaches the current encoder; the bitrate it was created with is the ceiling. */
    synchronized void setEncoder(RateControl rate, int bitrate) {
        this.rate = rate;
        this.targetBitrate = bitrate;
        this.bitrate = bitrate;
    }

    void sendConfig(int codec, int width, int height) {
        enqueue(new Item(new Wire.Writer().u8(Protocol.MEDIA_CONFIG).i32(codec).u16(width).u16(height).toByteArray(), false, true));
    }

    void sendPacket(int flags, long ptsUs, byte[] data, int len) {
        byte[] rec = new Wire.Writer().u8(Protocol.MEDIA_PACKET).u8(flags).u64(ptsUs).bytes(data, 0, len).toByteArray();
        boolean config = (flags & Protocol.PACKET_FLAG_CONFIG) != 0;
        boolean key = (flags & Protocol.PACKET_FLAG_KEY) != 0;
        synchronized (this) {
            if (waitForKey && !config) {
                if (!key) return;
                waitForKey = false;
            }
        }
        enqueue(new Item(rec, key, config));
    }

    private synchronized void enqueue(Item item) {
        queue.addLast(item);
        notifyAll();
    }

    long sentBytes() {
        return sentBytes;
    }

    void stop() {
        running = false;
        synchronized (this) {
            notifyAll();
        }
        channel.close();
        try {
            thread.join(1000);
        } catch (InterruptedException ignored) {
        }
    }

    private void run() {
        try {
            while (running) {
                Item item;
                synchronized (this) {
                    while (running && queue.isEmpty()) wait(500);
                    if (!running) break;
                    item = queue.peekFirst();
                    long age = System.nanoTime() - item.queuedNs;
                    if (age > BACKLOG_NS) {
                        dropBacklog();
                        if (queue.isEmpty()) continue;
                        item = queue.peekFirst();
                    } else {
                        adapt(age);
                    }
                    queue.pollFirst();
                }
                channel.write(item.record);
                sentBytes += item.record.length;
            }
        } catch (Exception e) {
            if (running) Ln.w("video channel closed: " + e);
        }
    }

    // Called with the lock held.
    private void dropBacklog() {
        int dropped = 0;
        ArrayDeque<Item> keep = new ArrayDeque<>();
        Item lastKey = null;
        for (Item i : queue) if (i.key) lastKey = i;
        boolean afterKey = false;
        for (Item i : queue) {
            if (i == lastKey) afterKey = true;
            if (i.config || afterKey) keep.add(i);
            else dropped++;
        }
        queue.clear();
        queue.addAll(keep);
        if (lastKey == null) {
            waitForKey = true;
            if (rate != null) rate.requestKeyframe();
        }
        decrease(0.6);
        Ln.i("network backlog: dropped " + dropped + " frames, bitrate now " + bitrate / 1000 + " kb/s");
    }

    private void adapt(long age) {
        long now = System.nanoTime();
        if (age > SLOW_NS) {
            lastSlowNs = now;
            if (now - lastDecreaseNs > 500_000_000L) decrease(0.8);
        } else if (bitrate < targetBitrate && now - lastSlowNs > RECOVER_NS && now - lastIncreaseNs > 1_000_000_000L) {
            lastIncreaseNs = now;
            setBitrate(Math.min(targetBitrate, (int) (bitrate * 1.15)));
        }
    }

    private void decrease(double factor) {
        lastDecreaseNs = System.nanoTime();
        lastSlowNs = lastDecreaseNs;
        setBitrate(Math.max(1_000_000, (int) (bitrate * factor)));
    }

    private void setBitrate(int bps) {
        if (bps == bitrate) return;
        bitrate = bps;
        if (rate != null) rate.setBitrate(bps);
    }
}
