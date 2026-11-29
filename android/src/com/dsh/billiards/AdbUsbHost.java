package com.dsh.billiards;

import android.app.Activity;
import android.app.PendingIntent;
import android.content.BroadcastReceiver;
import android.content.Context;
import android.content.Intent;
import android.content.IntentFilter;
import android.hardware.usb.UsbConstants;
import android.hardware.usb.UsbDevice;
import android.hardware.usb.UsbDeviceConnection;
import android.hardware.usb.UsbEndpoint;
import android.hardware.usb.UsbInterface;
import android.hardware.usb.UsbManager;
import android.os.Build;
import android.os.Handler;
import android.os.Looper;
import android.os.PowerManager;
import android.view.WindowManager;
import android.util.Base64;

import org.json.JSONObject;

import java.io.InputStream;
import java.io.OutputStream;
import java.net.InetAddress;
import java.net.ServerSocket;
import java.net.Socket;
import java.math.BigInteger;
import java.nio.ByteBuffer;
import java.nio.ByteOrder;
import java.security.KeyFactory;
import java.security.KeyPair;
import java.security.KeyPairGenerator;
import java.security.Signature;
import java.security.spec.PKCS8EncodedKeySpec;
import java.security.spec.X509EncodedKeySpec;
import java.security.interfaces.RSAPublicKey;
import java.util.concurrent.ArrayBlockingQueue;
import java.util.concurrent.CountDownLatch;
import java.util.concurrent.TimeUnit;

/**
 * Minimal Android USB Host ADB client for APK->APK.
 * Target phone must have USB debugging enabled and authorize this host.
 * Opens adb service tcp:8765 and exposes it as 127.0.0.1:8765 on this phone.
 */
public class AdbUsbHost {
    private static final int A_CNXN = 0x4e584e43;
    private static final int A_AUTH = 0x48545541;
    private static final int A_OPEN = 0x4e45504f;
    private static final int A_OKAY = 0x59414b4f;
    private static final int A_CLSE = 0x45534c43;
    private static final int A_WRTE = 0x45545257;
    private static final String ACTION = "com.dsh.billiards.ADB_USB_PERMISSION";
    private static final int PORT = 8765;

    private final Activity activity;
    private final UsbManager usb;
    private volatile boolean running;
    private UsbDeviceConnection conn;
    private UsbEndpoint epIn, epOut;
    private Thread reader, proxy;
    private ServerSocket proxyServer;
    private volatile String state = "idle";
    private volatile String message = "未连接";
    private volatile int nextLocal = 10;
    private volatile int activeLocal = -1;
    private volatile int activeRemote = -1;
    private volatile CountDownLatch openLatch;
    private final ArrayBlockingQueue<byte[]> incoming = new ArrayBlockingQueue<>(128);
    private KeyPair keyPair;
    private boolean authSignatureSent = false;
    private boolean authPublicKeySent = false;
    private int authSigMode = 0;
    private int generation = 0;
    private final StringBuilder diag = new StringBuilder();
    private final Handler handler = new Handler(Looper.getMainLooper());
    private PowerManager.WakeLock wakeLock;
    private UsbDevice pendingDevice;
    private final BroadcastReceiver receiver;

    public AdbUsbHost(Activity activity) {
        this.activity = activity;
        this.usb = (UsbManager) activity.getSystemService(Context.USB_SERVICE);
        this.receiver = new BroadcastReceiver() {
            @Override public void onReceive(Context context, Intent intent) {
                if (!ACTION.equals(intent.getAction())) return;
                UsbDevice d = intent.getParcelableExtra(UsbManager.EXTRA_DEVICE);
                boolean ok = intent.getBooleanExtra(UsbManager.EXTRA_PERMISSION_GRANTED, false);
                if (ok && d != null) openDevice(d);
                else fail("USB 调试授权被拒绝");
            }
        };
        IntentFilter f = new IntentFilter(ACTION);
        try {
            if (Build.VERSION.SDK_INT >= 33) activity.registerReceiver(receiver, f, Context.RECEIVER_NOT_EXPORTED);
            else activity.registerReceiver(receiver, f);
        } catch (Exception ignored) {}
    }

    public synchronized String start() {
        if (running) return status();
        keepAwake();
        if ("permission".equals(state) || "auth".equals(state)) return status();
        UsbDevice dev = findAdbDevice();
        if (dev == null) { fail("未检测到 ADB USB 设备：请在另一台手机开启 USB 调试，并确认数据线/OTG 角色"); return status(); }
        if (!usb.hasPermission(dev)) {
            pendingDevice = dev;
            state = "permission";
            message = "等待 USB 调试授权";
            log("USB permission requested");
            try {
                int flags = Build.VERSION.SDK_INT >= 23 ? PendingIntent.FLAG_MUTABLE : 0;
                PendingIntent pi = PendingIntent.getBroadcast(activity, 0, new Intent(ACTION).setPackage(activity.getPackageName()), flags);
                usb.requestPermission(dev, pi);
            } catch (Exception e) { fail("请求 USB 权限失败：" + e.getMessage()); }
            return status();
        }
        return openDevice(dev);
    }

    public synchronized void stop() {
        running = false;
        closeTransport();
        releaseAwake();
        state = "idle"; message = "已停止";
        notifyJs();
    }

    public String status() {
        try {
            JSONObject o = new JSONObject();
            o.put("ok", running && "connected".equals(state));
            o.put("state", state);
            o.put("message", message);
            o.put("port", PORT);
            o.put("log", diag.toString());
            return o.toString();
        } catch (Exception e) { return "{\"ok\":false,\"state\":\"error\"}"; }
    }

    private void log(String s) {
        synchronized (diag) {
            diag.append(System.currentTimeMillis() % 100000).append(' ').append(s).append('\n');
            if (diag.length() > 4000) diag.delete(0, diag.length() - 3000);
        }
    }

    private void fail(String msg) {
        state = "error"; message = msg; running = false;
        closeTransport();
        releaseAwake();
        notifyJs();
    }

    private void keepAwake() {
        try {
            handler.post(() -> {
                try { activity.getWindow().addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON); } catch (Exception ignored) {}
            });
            PowerManager pm = (PowerManager) activity.getSystemService(Context.POWER_SERVICE);
            if (pm != null) {
                wakeLock = pm.newWakeLock(PowerManager.PARTIAL_WAKE_LOCK, "yigan:adb-usb");
                wakeLock.setReferenceCounted(false);
                wakeLock.acquire(30 * 60 * 1000L);
            }
        } catch (Exception ignored) {}
    }

    private void releaseAwake() {
        try { if (wakeLock != null) wakeLock.release(); } catch (Exception ignored) {}
        wakeLock = null;
        try { handler.post(() -> { try { activity.getWindow().clearFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON); } catch (Exception ignored) {} }); } catch (Exception ignored) {}
    }

    private void closeTransport() {
        try { if (proxyServer != null) proxyServer.close(); } catch (Exception ignored) {}
        proxyServer = null;
        try { if (conn != null) conn.close(); } catch (Exception ignored) {}
        conn = null;
        epIn = null; epOut = null;
        incoming.clear();
    }

    private void notifyJs() {
        try { ((MainActivity) activity).postAdbStatus(status()); } catch (Exception ignored) {}
    }

    private UsbDevice findAdbDevice() {
        try {
            for (UsbDevice d : usb.getDeviceList().values()) {
                for (int i = 0; i < d.getInterfaceCount(); i++) {
                    UsbInterface it = d.getInterface(i);
                    if (it.getInterfaceClass() == 0xff && it.getInterfaceSubclass() == 0x42 && it.getInterfaceProtocol() == 0x01) return d;
                }
            }
        } catch (Exception ignored) {}
        return null;
    }

    private synchronized String openDevice(UsbDevice dev) {
        closeTransport();
        final int gen = ++generation;
        try {
            UsbInterface use = null;
            UsbEndpoint in = null, out = null;
            for (int i = 0; i < dev.getInterfaceCount(); i++) {
                UsbInterface it = dev.getInterface(i);
                if (it.getInterfaceClass() != 0xff || it.getInterfaceSubclass() != 0x42 || it.getInterfaceProtocol() != 0x01) continue;
                for (int j = 0; j < it.getEndpointCount(); j++) {
                    UsbEndpoint e = it.getEndpoint(j);
                    if (e.getType() != UsbConstants.USB_ENDPOINT_XFER_BULK) continue;
                    if (e.getDirection() == UsbConstants.USB_DIR_IN) in = e; else out = e;
                }
                if (in != null && out != null) { use = it; break; }
            }
            if (use == null || in == null || out == null) { fail("ADB 接口缺少 bulk 端点"); return status(); }
            conn = usb.openDevice(dev);
            if (conn == null || !conn.claimInterface(use, true)) { fail("无法打开/占用 ADB USB 接口"); return status(); }
            epIn = in; epOut = out;
            keyPair = loadOrCreateKey();
            authSignatureSent = false;
            authPublicKeySent = false;
            authSigMode = 0;
            running = true; state = "auth"; message = "ADB 认证中，请在另一台手机允许 USB 调试";
            log("USB opened " + dev.getDeviceName());
            final UsbDeviceConnection readConn = conn;
            final UsbEndpoint readEp = epIn;
            reader = new Thread(() -> readLoop(readConn, readEp, gen), "yigan-adb-usb-read");
            reader.setDaemon(true); reader.start();
            send(A_CNXN, 0x01000000, 4096, "host::features=shell_v2,cmd,stat_v2".getBytes("UTF-8"));
            notifyJs();
            return status();
        } catch (Exception e) { fail("ADB 启动失败：" + e.getMessage()); return status(); }
    }

    private void readLoop(UsbDeviceConnection readConn, UsbEndpoint readEp, int gen) {
        byte[] h = new byte[24];
        try {
            while (running) {
                if (gen != generation || !readExact(readConn, readEp, h, 24)) break;
                ByteBuffer b = ByteBuffer.wrap(h).order(ByteOrder.LITTLE_ENDIAN);
                int cmd = b.getInt(), a0 = b.getInt(), a1 = b.getInt(), len = b.getInt();
                b.getInt();
                int magic = b.getInt();
                if (magic != (cmd ^ 0xffffffff)) break;
                if (len < 0 || len > 1024 * 1024) break;
                byte[] data = new byte[len];
                if (len > 0 && !readExact(readConn, readEp, data, len)) break;
                log("RX cmd=" + cmd + " a0=" + a0 + " a1=" + a1 + " len=" + len);
                log("branch AUTH eq=" + (cmd == A_AUTH) + " token=" + (a0 == 1));
                if (cmd == A_AUTH) {
                    if ("connected".equals(state)) { log("ignore AUTH after CNXN"); }
                    else if (a0 == 1) auth(data);
                } else if (cmd == A_CNXN) {
                    activeLocal = 0; activeRemote = 0;
                    state = "connected"; message = "ADB 已连接，本地代理 127.0.0.1:" + PORT;
                    log("CNXN connected");
                    startProxy();
                    notifyJs();
                    new Thread(() -> {
                        try {
                            openStream();
                            log("ADB stream tcp:8765 open");
                        } catch (Exception e) {
                            log("ADB open stream failed: " + e.getMessage());
                        }
                    }, "yigan-adb-open").start();
                } else if (cmd == A_OKAY) {
                    if (a1 == activeLocal) {
                        if (a0 != 0) activeRemote = a0;
                        if (openLatch != null) openLatch.countDown();
                    } else {
                        log("ignore OKAY local=" + a1 + " active=" + activeLocal);
                    }
                } else if (cmd == A_WRTE) {
                    if (a1 != activeLocal) {
                        log("ignore WRTE local=" + a1 + " active=" + activeLocal);
                    } else {
                        if (data.length > 0) incoming.offer(data);
                        send(A_OKAY, a1, a0, null);
                    }
                } else if (cmd == A_CLSE) {
                    if (a1 != activeLocal) {
                        log("ignore CLSE local=" + a1 + " active=" + activeLocal);
                    } else {
                        activeRemote = 0;
                        incoming.offer(new byte[0]);
                    }
                }
            }
        } catch (Exception ignored) {
        } finally {
            if (running && gen == generation) fail("ADB 连接断开");
        }
    }

    private void auth(byte[] token) {
        log("auth enter len=" + (token == null ? 0 : token.length) + " sigSent=" + authSignatureSent + " keySent=" + authPublicKeySent + " mode=" + authSigMode);
        try {
            if (authSignatureSent && !authPublicKeySent) {
                sendPublicKey();
                return;
            }
            byte[] sig = signToken(token, authSigMode);
            log("auth signature mode=" + authSigMode + " len=" + sig.length);
            send(A_AUTH, 2, 0, sig);
            authSignatureSent = true;
            state = "auth";
            message = authPublicKeySent ? "已授权，正在完成 ADB 认证" : "ADB 签名已发送，等待授权";
            log("TX AUTH signature mode=" + authSigMode);
            authSigMode = (authSigMode + 1) % 3;
            notifyJs();
        } catch (Exception e) {
            log("auth exception " + e);
            fail("ADB 认证失败：" + e.getMessage());
        }
    }

    private static final byte[] SHA1_DIGEST_INFO = new byte[]{
        0x30, 0x21, 0x30, 0x09, 0x06, 0x05, 0x2b, 0x0e,
        0x03, 0x02, 0x1a, 0x05, 0x00, 0x04, 0x14
    };

    private byte[] signToken(byte[] token, int mode) throws Exception {
        if (mode == 0) {
            // adb uses RSA PKCS#1 v1.5 over SHA1 DigestInfo + the 20-byte token,
            // i.e. the token is already the digest and must NOT be hashed again.
            byte[] data = new byte[SHA1_DIGEST_INFO.length + token.length];
            System.arraycopy(SHA1_DIGEST_INFO, 0, data, 0, SHA1_DIGEST_INFO.length);
            System.arraycopy(token, 0, data, SHA1_DIGEST_INFO.length, token.length);
            Signature s = Signature.getInstance("NONEwithRSA");
            s.initSign(keyPair.getPrivate());
            s.update(data);
            return s.sign();
        }
        if (mode == 1) {
            javax.crypto.Cipher c = javax.crypto.Cipher.getInstance("RSA/ECB/PKCS1Padding");
            c.init(javax.crypto.Cipher.PRIVATE_KEY, keyPair.getPrivate());
            return c.doFinal(token);
        }
        Signature s = Signature.getInstance("SHA1withRSA");
        s.initSign(keyPair.getPrivate());
        s.update(token);
        return s.sign();
    }


    private KeyPair loadOrCreateKey() throws Exception {
        android.content.SharedPreferences p = activity.getSharedPreferences("yigan_adb", Context.MODE_PRIVATE);
        String priv = p.getString("private", "");
        String pub = p.getString("public", "");
        if (!priv.isEmpty() && !pub.isEmpty()) {
            try {
                KeyFactory kf = KeyFactory.getInstance("RSA");
                java.security.PrivateKey sk = kf.generatePrivate(new PKCS8EncodedKeySpec(Base64.decode(priv, Base64.NO_WRAP)));
                java.security.PublicKey pk = kf.generatePublic(new X509EncodedKeySpec(Base64.decode(pub, Base64.NO_WRAP)));
                log("RSA key loaded");
                return new KeyPair(pk, sk);
            } catch (Exception e) { log("RSA load failed " + e); }
        }
        KeyPair kp = KeyPairGenerator.getInstance("RSA").generateKeyPair();
        try {
            p.edit()
                .putString("private", Base64.encodeToString(kp.getPrivate().getEncoded(), Base64.NO_WRAP))
                .putString("public", Base64.encodeToString(kp.getPublic().getEncoded(), Base64.NO_WRAP))
                .apply();
        } catch (Exception ignored) {}
        log("RSA key generated");
        return kp;
    }

    private void sendPublicKey() {
        try {
            if (authPublicKeySent) return;
            send(A_AUTH, 3, 0, publicKey().getBytes("UTF-8"));
            authPublicKeySent = true;
            authSigMode = 0;
            state = "auth";
            message = "已发送 ADB 公钥，请在另一台手机点允许";
            log("TX AUTH publickey");
            notifyJs();
        } catch (Exception e) { fail("ADB 公钥失败：" + e.getMessage()); }
    }

    private String publicKey() {
        try {
            RSAPublicKey pub = (RSAPublicKey) keyPair.getPublic();
            BigInteger n = pub.getModulus();
            BigInteger e = pub.getPublicExponent();
            int words = n.bitLength() / 32;
            if (words <= 0 || words > 64) return "";
            int size = words * 4;
            byte[] nLe = leFixed(n, size);
            byte[] n0Le = java.util.Arrays.copyOf(nLe, Math.min(4, nLe.length));
            BigInteger n0 = new BigInteger(1, reverse(n0Le));
            BigInteger mod32 = BigInteger.ONE.shiftLeft(32);
            BigInteger inv = n0.modInverse(mod32);
            BigInteger n0inv = mod32.subtract(inv).mod(mod32);
            BigInteger r = BigInteger.ONE.shiftLeft(size * 8);
            byte[] rrLe = leFixed(r.multiply(r).mod(n), size);
            ByteBuffer b = ByteBuffer.allocate(8 + size * 2 + 4).order(ByteOrder.LITTLE_ENDIAN);
            b.putInt(words);
            b.putInt(n0inv.intValue());
            b.put(nLe);
            b.put(rrLe);
            b.putInt(e.intValue());
            return Base64.encodeToString(b.array(), Base64.NO_WRAP) + " yigan@android";
        } catch (Exception ex) {
            log("publicKey exception " + ex);
            return "";
        }
    }

    private static byte[] leFixed(BigInteger value, int size) {
        byte[] be = value.toByteArray();
        int off = (be.length > 1 && be[0] == 0) ? 1 : 0;
        byte[] out = new byte[size];
        for (int i = 0; i < size && off + i < be.length; i++) out[i] = be[be.length - 1 - i];
        return out;
    }

    private static byte[] reverse(byte[] b) {
        byte[] r = new byte[b.length];
        for (int i = 0; i < b.length; i++) r[i] = b[b.length - 1 - i];
        return r;
    }



    private void startProxy() {
        if (proxy != null) return;
        log("start local proxy");
        proxy = new Thread(() -> {
            try {
                proxyServer = new ServerSocket(PORT, 8, InetAddress.getByName("127.0.0.1"));
                while (running) {
                    Socket s = proxyServer.accept();
                    handleHttp(s);
                }
            } catch (Exception e) { log("proxy error " + e.getMessage()); }
        }, "yigan-adb-proxy");
        proxy.setDaemon(true); proxy.start();
    }

    private synchronized void openStream() throws Exception {
        log("open stream tcp:8765 active=" + activeRemote);
        if (activeRemote != 0) return;
        int local = ++nextLocal;
        activeLocal = local; activeRemote = 0;
        openLatch = new CountDownLatch(1);
        byte[] svc = ("tcp:" + PORT + "\0").getBytes("UTF-8");
        send(A_OPEN, local, 0, svc);
        if (!openLatch.await(10, TimeUnit.SECONDS)) throw new Exception("ADB OPEN 超时");
        log("stream remote=" + activeRemote);
        openLatch = null;
        if (activeRemote == 0) throw new Exception("ADB 服务未打开");
    }

    private void handleHttp(Socket s) {
        try {
            log("local http accepted");
            openStream();
            InputStream in = s.getInputStream();
            OutputStream out = s.getOutputStream();
            Thread t = new Thread(() -> {
                try {
                    while (running) {
                        byte[] d = incoming.take();
                        if (d.length == 0) break;
                        out.write(d); out.flush();
                    }
                } catch (Exception ignored) {}
                try { s.close(); } catch (Exception ignored) {}
            });
            t.setDaemon(true); t.start();
            byte[] buf = new byte[2048];
            int n;
            while ((n = in.read(buf)) > 0) send(A_WRTE, activeLocal, activeRemote, java.util.Arrays.copyOf(buf, n));
            // HTTP clients may half-close the request side; do not close the ADB
            // stream before the response arrives.
            try { s.shutdownOutput(); } catch (Exception ignored) {}
            try { t.join(15000); } catch (Exception ignored) {}
        } catch (Exception e) {
            log("http proxy error " + e.getMessage());
            try { s.close(); } catch (Exception ignored) {}
        }
    }

    private boolean readExact(UsbDeviceConnection c, UsbEndpoint ep, byte[] buf, int len) {
        int off = 0;
        while (off < len && running) {
            int n = c.bulkTransfer(ep, buf, off, len - off, 1500);
            if (n <= 0) return false;
            off += n;
        }
        return off == len;
    }

    private synchronized void send(int cmd, int a0, int a1, byte[] data) {
        if (conn == null) return;
        int len = data == null ? 0 : data.length;
        ByteBuffer b = ByteBuffer.allocate(24).order(ByteOrder.LITTLE_ENDIAN);
        b.putInt(cmd); b.putInt(a0); b.putInt(a1); b.putInt(len); b.putInt(len == 0 ? 0 : sum(data)); b.putInt(cmd ^ 0xffffffff);
        try {
            log("TX cmd=" + cmd + " a0=" + a0 + " a1=" + a1 + " len=" + len);
            conn.bulkTransfer(epOut, b.array(), 24, 1000);
            if (len > 0) conn.bulkTransfer(epOut, data, len, 2000);
        } catch (Exception ignored) {}
    }

    private static int sum(byte[] d) { int s = 0; for (byte b : d) s += (b & 0xff); return s; }
}
