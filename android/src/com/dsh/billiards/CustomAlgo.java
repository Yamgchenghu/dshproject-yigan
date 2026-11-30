package com.dsh.billiards;

/** JNI contract for a user-supplied C++ algorithm. */
public final class CustomAlgo {
    private static volatile boolean loaded = false;
    private static volatile String name = "";

    public static native String nativeChoose(String stateJson);

    public static synchronized String load(String path, String label) throws Exception {
        if (loaded) throw new Exception("已加载算法；切换插件需要重启 App");
        System.load(path);
        loaded = true;
        name = label == null ? "" : label;
        return statusJson(true, name, "");
    }

    public static String choose(String stateJson) {
        if (!loaded) return "{\"error\":\"未加载自定义算法\"}";
        try { return nativeChoose(stateJson == null ? "{}" : stateJson); }
        catch (Throwable e) { return "{\"error\":\"" + String.valueOf(e.getMessage()).replace("\"", "'") + "\"}"; }
    }

    public static boolean isLoaded() { return loaded; }

    public static String status() { return statusJson(loaded, name, ""); }

    private static String statusJson(boolean ok, String n, String error) {
        try {
            org.json.JSONObject o = new org.json.JSONObject();
            o.put("ok", ok);
            o.put("loaded", loaded);
            o.put("name", n == null ? "" : n);
            o.put("error", error == null ? "" : error);
            return o.toString();
        } catch (Exception e) { return "{\"ok\":false,\"loaded\":false}"; }
    }
}
