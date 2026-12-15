using System.Text;

namespace NewLife.IP;

/// <summary>IP数据库文本编码</summary>
/// <remarks>
/// 纯真兼容库传统使用 GB2312/GBK；GB18030 是其超集，既能正确读取既有数据，
/// 又能在 DB-IP CSV 转换时保留中文以外的地名（带音标拉丁字母、阿拉伯文、韩文等）。
/// .NET Framework 自带代码页；非 .NET Framework 目标首次使用时注册 <c>CodePagesEncodingProvider</c>，
/// 其中 netstandard2.0、net6.0~net10.0 由包引用提供程序，net11.0 由共享框架提供程序。
/// </remarks>
internal static class IpEncoding
{
    /// <summary>数据库文本编码。GB18030，兼容 GB2312/GBK</summary>
    public static Encoding Db { get; } = Create();

    /// <summary>编码不可用时的原因。为空表示可用；用户可见，配合日志一次性提示部署要求</summary>
    public static String Error { get; private set; }

    private static Encoding Create()
    {
#if !NETFRAMEWORK
        // .NET Core/Android/iOS 默认只带 Unicode 编码，GB18030 需先注册代码页提供程序；net11.0 的程序集来自共享框架，同样需要注册
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
#endif
        try
        {
            return Encoding.GetEncoding("GB18030");
        }
        catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException)
        {
            // 极端裁剪 / InvariantGlobalization 环境缺少 GB18030 时退回 GB2312（.NET 中映射为 GBK），保证既有纯真库仍可读取
            try
            {
                return Encoding.GetEncoding("GB2312");
            }
            catch (Exception ex2) when (ex2 is ArgumentException || ex2 is NotSupportedException)
            {
                // 两种编码都不可用：返回 ASCII 兜底避免类型初始化崩溃，由 Error 与日志告知用户
                Error = "GB18030/GB2312 code pages are unavailable; set InvariantGlobalization=false or reference System.Text.Encoding.CodePages. IP database text will be garbled.";
                return Encoding.ASCII;
            }
        }
    }
}
