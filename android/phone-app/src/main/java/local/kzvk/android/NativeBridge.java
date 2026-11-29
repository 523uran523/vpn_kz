package local.kzvk.android;

public final class NativeBridge {
    static { System.loadLibrary("kzvk"); }
    private NativeBridge() {}
    public static native String validateProfile(String json);
    public static native String validateKZ(String json);
    public static native String generateKeys();
    public static native int start(int tunFd, String profileJson, String mode);
    public static native void stop();
    public static native String status();
    public static native void pathChanged();
    public static boolean protectFd(int fd) { return VkVpnService.protectFd(fd); }
}
