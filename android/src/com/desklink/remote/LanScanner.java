package com.desklink.remote;

import android.os.Handler;
import android.os.Looper;
import org.json.JSONObject;
import java.net.DatagramPacket;
import java.net.DatagramSocket;
import java.net.Inet4Address;
import java.net.InetAddress;
import java.net.InterfaceAddress;
import java.net.NetworkInterface;
import java.net.SocketTimeoutException;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.Collections;
import java.util.Enumeration;
import java.util.HashSet;
import java.util.List;
import java.util.Set;

public final class LanScanner {
    private static final int DISCOVERY_PORT = 8766;
    private static final int SCAN_TIMEOUT_MS = 1400;
    private static final byte[] REQUEST_BYTES = "DESKLINK_DISCOVER".getBytes(StandardCharsets.UTF_8);

    public static final class DiscoveredPc {
        public final String name;
        public final String ip;
        public final int port;
        public final String url;

        public DiscoveredPc(String name, String ip, int port) {
            this.name = name;
            this.ip = ip;
            this.port = port;
            this.url = "http://" + ip + ":" + port;
        }
    }

    public interface Callback {
        void onResult(List<DiscoveredPc> found);
    }

    public static void scan(Callback callback) {
        Handler main = new Handler(Looper.getMainLooper());
        new Thread(() -> {
            List<DiscoveredPc> results = doScan();
            main.post(() -> callback.onResult(results));
        }, "DeskLink-LanScanner").start();
    }

    private static List<DiscoveredPc> doScan() {
        List<DiscoveredPc> found = new ArrayList<>();
        Set<String> seen = new HashSet<>();

        DatagramSocket socket = null;
        try {
            socket = new DatagramSocket();
            socket.setBroadcast(true);
            socket.setSoTimeout(300);

            Set<InetAddress> targets = collectBroadcastAddresses();
            for (InetAddress target : targets) {
                try {
                    DatagramPacket pkt = new DatagramPacket(REQUEST_BYTES, REQUEST_BYTES.length, target, DISCOVERY_PORT);
                    socket.send(pkt);
                } catch (Exception ignored) {
                }
            }

            long deadline = System.currentTimeMillis() + SCAN_TIMEOUT_MS;
            byte[] buf = new byte[2048];
            while (System.currentTimeMillis() < deadline) {
                try {
                    DatagramPacket resp = new DatagramPacket(buf, buf.length);
                    socket.receive(resp);
                    String ip = resp.getAddress().getHostAddress();
                    if (ip == null || !seen.add(ip)) continue;

                    String json = new String(resp.getData(), resp.getOffset(), resp.getLength(), StandardCharsets.UTF_8);
                    JSONObject obj = new JSONObject(json);
                    if (!"DeskLink".equalsIgnoreCase(obj.optString("app"))) continue;

                    String name = obj.optString("name", ip);
                    int port = obj.optInt("port", 8765);
                    if (port < 1024 || port > 65535) port = 8765;
                    found.add(new DiscoveredPc(name, ip, port));
                } catch (SocketTimeoutException ignored) {
                } catch (Exception ignored) {
                }
            }
        } catch (Exception ignored) {
        } finally {
            if (socket != null) socket.close();
        }

        return found;
    }

    private static Set<InetAddress> collectBroadcastAddresses() {
        Set<InetAddress> targets = new HashSet<>();
        try {
            targets.add(InetAddress.getByName("255.255.255.255"));
            Enumeration<NetworkInterface> nics = NetworkInterface.getNetworkInterfaces();
            if (nics != null) {
                for (NetworkInterface ni : Collections.list(nics)) {
                    if (!ni.isUp() || ni.isLoopback()) continue;
                    for (InterfaceAddress ia : ni.getInterfaceAddresses()) {
                        if (ia.getAddress() instanceof Inet4Address && ia.getBroadcast() != null) {
                            targets.add(ia.getBroadcast());
                        }
                    }
                }
            }
        } catch (Exception ignored) {
        }
        return targets;
    }
}
