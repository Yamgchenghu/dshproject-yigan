namespace Yigan;

/// <summary>版本号常量。联机上报一律用 APK 版号，EXE 自己的构建号只用于界面与诊断。</summary>
public static class Program
{
    /// <summary>APK 版本号：联机握手/版本校验都用它，必须与上游 web/game.js 的 APP_VERSION 一致。</summary>
    public const string AppVersion = "1.4.49";

    /// <summary>EXE 完整版本号：{APK 版本}.{EXE 修改次数}，用于窗口标题、关于页与安装包文件名。</summary>
    public const string ExeVersion = "1.4.49.1";

    /// <summary>联机协议版本，必须与 APK 保持一致。</summary>
    public const string NetVersion = "yigan-lan-3";
}
