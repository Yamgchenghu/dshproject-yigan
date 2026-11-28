package com.dsh.billiards;

import org.json.JSONArray;
import org.json.JSONObject;

import java.io.BufferedInputStream;
import java.io.ByteArrayOutputStream;
import java.io.InputStream;
import java.io.OutputStream;
import java.net.Inet4Address;
import java.net.InetAddress;
import java.net.InetSocketAddress;
import java.net.DatagramSocket;
import java.net.DatagramPacket;
import java.net.NetworkInterface;
import java.net.ServerSocket;
import java.net.Socket;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.Collections;
import java.util.Enumeration;
import java.util.List;
import java.util.Map;
import java.util.concurrent.CompletableFuture;
import java.util.concurrent.ConcurrentHashMap;
import java.util.concurrent.ConcurrentLinkedQueue;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.TimeUnit;
import java.util.concurrent.atomic.AtomicBoolean;
import java.util.concurrent.atomic.AtomicInteger;

/**
 * Very small local HTTP relay for the LAN room.
 * It does not know the game; it queues /sync requests for the WebView host and
 * writes back the JSON that JavaScript supplies.
 */
public class LanHost {
    private final AtomicBoolean running = new AtomicBoolean(false);
    private final AtomicInteger seq = new AtomicInteger(0);
    private final ConcurrentLinkedQueue<Request> inbox = new ConcurrentLinkedQueue<>();
    private final Map<String, Request> waiting = new ConcurrentHashMap<>();
    private ExecutorService pool;
    private ServerSocket server;
    private Thread acceptThread;
    private Thread discoveryThread;
    private DatagramSocket discoverySocket;
    private int port;

    static class Request {
        final String id;
        final String body;
        final CompletableFuture<String> future = new CompletableFuture<>();
        Request(String id, String body) { this.id = id; this.body = body; }
    }

    public synchronized String start(int requestedPort) {
        stop();
        try {
            ServerSocket ss = new ServerSocket();
            ss.setReuseAddress(true);
            ss.bind(new InetSocketAddress("0.0.0.0", requestedPort), 8);
            server = ss;
            port = ss.getLocalPort();
            running.set(true);
            pool = Executors.newCachedThreadPool();
            acceptThread = new Thread(() -> {
                while (running.get()) {
                    try {
                        Socket s = server.accept();
                        pool.execute(() -> handle(s));
                    } catch (Exception e) {
                        if (running.get()) {
                            // keep accepting after a bad client
                        }
                    }
                }
            }, "yigan-lan-accept");
            acceptThread.setDaemon(true);
            acceptThread.start();
            startDiscovery();

            JSONObject out = new JSONObject();
            out.put("ok", true);
            out.put("port", port);
            List<String> ips = localIps();
            JSONArray arr = new JSONArray();
            for (String ip : ips) arr.put(ip);
            out.put("ips", arr);
            if (!ips.isEmpty()) out.put("ip", ips.get(0));
            return out.toString();
        } catch (Exception e) {
            stop();
            try {
                JSONObject out = new JSONObject();
                out.put("ok", false);
                out.put("error", e.getMessage() == null ? "无法开服" : e.getMessage());
                return out.toString();
            } catch (Exception ignored) {
                return "{\"ok\":false,\"error\":\"无法开服\"}";
            }
        }
    }

    public String poll() {
        JSONArray arr = new JSONArray();
        try {
            Request r;
            int n = 0;
            while (n < 16 && (r = inbox.poll()) != null) {
                JSONObject o = new JSONObject();
                o.put("id", r.id);
                o.put("body", r.body == null ? "" : r.body);
                arr.put(o);
                n++;
            }
        } catch (Exception ignored) {
        }
        return arr.toString();
    }

    public void reply(String id, String body) {
        if (id == null) return;
        Request r = waiting.remove(id);
        if (r != null) r.future.complete(body == null ? "{}" : body);
    }

    public synchronized void stop() {
        running.set(false);
        try { if (server != null) server.close(); } catch (Exception ignored) {}
        try { if (discoverySocket != null) discoverySocket.close(); } catch (Exception ignored) {}
        discoverySocket = null;
        discoveryThread = null;
        server = null;
        for (Request r : waiting.values()) r.future.complete("{\"ok\":false,\"error\":\"server stopped\"}");
        waiting.clear();
        inbox.clear();
        if (pool != null) {
            pool.shutdownNow();
            pool = null;
        }
        acceptThread = null;
    }

    private void handle(Socket socket) {
        try {
            socket.setSoTimeout(15000);
            BufferedInputStream in = new BufferedInputStream(socket.getInputStream());
            String requestLine = readLine(in);
            if (requestLine == null) { socket.close(); return; }
            String[] parts = requestLine.split(" ");
            String method = parts.length > 0 ? parts[0] : "";
            String path = parts.length > 1 ? parts[1] : "/";
            int contentLength = 0;
            String line;
            while ((line = readLine(in)) != null && !line.isEmpty()) {
                int i = line.indexOf(':');
                if (i > 0 && line.substring(0, i).trim().equalsIgnoreCase("Content-Length")) {
                    try { contentLength = Integer.parseInt(line.substring(i + 1).trim()); } catch (Exception ignored) {}
                }
            }
            if (method.equals("OPTIONS")) {
                writeResponse(socket, 204, "");
                return;
            }
            if (!method.equals("POST") || !path.startsWith("/sync")) {
                writeResponse(socket, 404, "{\"ok\":false,\"error\":\"not found\"}");
                return;
            }
            if (contentLength < 0) contentLength = 0;
            if (contentLength > 256 * 1024) {
                writeResponse(socket, 413, "{\"ok\":false,\"error\":\"too large\"}");
                return;
            }
            byte[] body = new byte[contentLength];
            int read = 0;
            while (read < contentLength) {
                int n = in.read(body, read, contentLength - read);
                if (n < 0) break;
                read += n;
            }
            Request req = new Request("r" + seq.incrementAndGet(), new String(body, 0, read, StandardCharsets.UTF_8));
            waiting.put(req.id, req);
            inbox.add(req);
            String result;
            try {
                result = req.future.get(12, TimeUnit.SECONDS);
            } catch (Exception e) {
                waiting.remove(req.id);
                writeResponse(socket, 504, "{\"ok\":false,\"error\":\"host busy\"}");
                return;
            }
            writeResponse(socket, 200, result);
        } catch (Exception ignored) {
            try { socket.close(); } catch (Exception e2) { /* ignore */ }
        }
    }

    private static String readLine(InputStream in) throws Exception {
        ByteArrayOutputStream b = new ByteArrayOutputStream();
        int c;
        while ((c = in.read()) != -1) {
            if (c == '\n') break;
            if (c != '\r') b.write(c);
            if (b.size() > 8192) break;
        }
        if (c == -1 && b.size() == 0) return null;
        return b.toString("UTF-8");
    }

    private static void writeResponse(Socket socket, int status, String body) {
        try {
            byte[] data = (body == null ? "" : body).getBytes(StandardCharsets.UTF_8);
            String reason = status == 200 ? "OK" : status == 204 ? "No Content" : status == 404 ? "Not Found" : "Error";
            String head = "HTTP/1.1 " + status + " " + reason + "\r\n"
                    + "Content-Type: application/json; charset=utf-8\r\n"
                    + "Access-Control-Allow-Origin: *\r\n"
                    + "Access-Control-Allow-Headers: content-type\r\n"
                    + "Access-Control-Allow-Methods: POST, OPTIONS\r\n"
                    + "Content-Length: " + data.length + "\r\n"
                    + "Connection: close\r\n\r\n";
            OutputStream out = socket.getOutputStream();
            out.write(head.getBytes(StandardCharsets.UTF_8));
            out.write(data);
            out.flush();
        } catch (Exception ignored) {
        } finally {
            try { socket.close(); } catch (Exception ignored) {}
        }
    }

    private void startDiscovery() {
        try {
            final int httpPort = port;
            discoverySocket = new DatagramSocket(null);
            discoverySocket.setReuseAddress(true);
            discoverySocket.bind(new InetSocketAddress(8767));
            discoverySocket.setBroadcast(true);
            discoveryThread = new Thread(() -> {
                byte[] buf = new byte[256];
                while (running.get()) {
                    try {
                        DatagramPacket p = new DatagramPacket(buf, buf.length);
                        discoverySocket.receive(p);
                        String msg = new String(p.getData(), 0, p.getLength(), StandardCharsets.UTF_8);
                        if (msg.startsWith("YIGAN_DISCOVER")) {
                            String reply = "{\"service\":\"yigan\",\"port\":" + httpPort + "}";
                            byte[] out = reply.getBytes(StandardCharsets.UTF_8);
                            discoverySocket.send(new DatagramPacket(out, out.length, p.getAddress(), p.getPort()));
                        }
                    } catch (Exception e) {
                        if (!running.get()) break;
                    }
                }
            }, "yigan-lan-discovery");
            discoveryThread.setDaemon(true);
            discoveryThread.start();
        } catch (Exception ignored) {}
    }

    private static List<String> localIps() {
        List<String> wifi = new ArrayList<>();
        List<String> other = new ArrayList<>();
        try {
            Enumeration<NetworkInterface> ifaces = NetworkInterface.getNetworkInterfaces();
            while (ifaces != null && ifaces.hasMoreElements()) {
                NetworkInterface nif = ifaces.nextElement();
                if (!nif.isUp() || nif.isLoopback()) continue;
                String name = nif.getName() == null ? "" : nif.getName().toLowerCase();
                if (name.startsWith("tun") || name.startsWith("rmnet") || name.startsWith("docker")
                        || name.startsWith("p2p") || name.startsWith("veth")) continue;
                Enumeration<InetAddress> addrs = nif.getInetAddresses();
                while (addrs.hasMoreElements()) {
                    InetAddress a = addrs.nextElement();
                    if (a instanceof Inet4Address && !a.isLoopbackAddress() && !a.isLinkLocalAddress()) {
                        String ip = a.getHostAddress();
                        if (ip == null) continue;
                        boolean preferred = name.startsWith("wlan") || name.startsWith("ap")
                                || name.startsWith("eth") || name.startsWith("wifi");
                        List<String> dest = preferred ? wifi : other;
                        if (!wifi.contains(ip) && !other.contains(ip)) dest.add(ip);
                    }
                }
            }
        } catch (Exception ignored) {
        }
        Collections.sort(wifi);
        Collections.sort(other);
        wifi.addAll(other);
        return wifi;
    }
}
