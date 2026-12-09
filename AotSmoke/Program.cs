// NewLife.IP NativeAOT compatibility smoke test.
// Runs a fixed set of scenarios against the library and reports PASS/FAIL per scenario.
// Same binary is run under JIT (dotnet run) and NativeAOT (publish) to compare.
//
// 说明：AOT 能力验收冒烟件，由 .github/workflows/aot.yml 的 aot 矩阵自动执行（非 0 退出码即失败）。
using System.Globalization;
using System.Net;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using NewLife;
using NewLife.Caching;
using NewLife.IP;
using NewLife.Log;
using NewLife.Net;
using XUnitTest;

try { Console.OutputEncoding = Encoding.UTF8; } catch { }
// 注意：此处故意不注册 CodePagesEncodingProvider，由库在首次使用 IpCsv/IpDatabase 时自动注册。
// 但 System.Text.Encoding.CodePages 本身是库的编译期依赖，裁剪时需要被保留，这里先加载一次把问题暴露在冒烟里
try
{
    _ = typeof(CodePagesEncodingProvider).FullName;
    Console.WriteLine("[diag] CodePagesEncodingProvider available");
}
catch (Exception ex)
{
    Console.WriteLine($"[diag] CodePagesEncodingProvider missing: {ex.GetType().Name}");
}

Console.WriteLine("=== NewLife.IP AOT smoke ===");
Console.WriteLine($"framework={RuntimeInformation.FrameworkDescription}");
Console.WriteLine($"IsDynamicCodeSupported={RuntimeFeature.IsDynamicCodeSupported}");

var results = new List<(String Name, Boolean Ok, String Error)>();
void Run(String name, Action action)
{
    try
    {
        action();
        results.Add((name, true, ""));
        Console.WriteLine($"[PASS] {name}");
    }
    catch (Exception ex)
    {
        results.Add((name, false, $"{ex.GetType().Name}: {ex.Message}"));
        Console.WriteLine($"[FAIL] {name} -> {ex.GetType().Name}: {ex.Message}");
        Console.WriteLine(ex.StackTrace);
    }
}

var temp = Path.Combine(Path.GetTempPath(), "ip-aot-smoke-" + Guid.NewGuid().ToString("N")[..8]);
Directory.CreateDirectory(temp);
XTrace.Log = new TextFileLog { LogPath = temp };
Console.WriteLine($"[diag] temp={temp}");

try
{
    // ============ 运行时多语言编码（不预注册代码页，验证库自动注册 + GB18030 无损） ============

    Run("IpCsv_AutoRegister", () =>
    {
        var csvFile = Path.Combine(temp, "auto.csv");
        var dbFile = Path.Combine(temp, "auto.ip");
        var longName = "中国–" + new String('北', 40) + "–São Paulo–القاهرة–😀";
        File.WriteAllText(csvFile, "start_ip,end_ip,country_code,country_name,state_prov,district,city\n" +
            "1.0.0.0,1.0.0.255,BR,Brazil,São Paulo,São Paulo,São Paulo\n" +
            "2.0.0.0,2.0.0.255,CN,China,Beijing,Beijing," + longName + "\n", new UTF8Encoding(false));

        if (IpCsv.Convert(csvFile, dbFile) != 2) throw new Exception("count");

        using var db = new IpDatabase().SetFile(dbFile);
        var (br, _) = db.GetAddress("1.0.0.10".ToUInt32IP());
        if (br != "Brazil–São Paulo–São Paulo–São Paulo") throw new Exception(br);
        var (cn, _) = db.GetAddress("2.0.0.10".ToUInt32IP());
        if (cn != "China–Beijing–Beijing–" + longName) throw new Exception(cn);
    });

    // ============ CONV IP 地址转换 ============

    Run("IpHelper_StringRoundtrip", () =>
    {
        if ("1.2.3.4".ToUInt32IP() != 0x01020304u) throw new Exception("ToUInt32IP");
        if (0x01020304u.ToStringIP() != "001.002.003.004") throw new Exception($"ToStringIP={0x01020304u.ToStringIP()}");
        if ("255.255.255.255".ToUInt32IP() != 0xFFFFFFFFu) throw new Exception("ToUInt32IP 边界");
    });

    Run("IpHelper_AddressRoundtrip", () =>
    {
        if (IPAddress.Parse("8.8.4.4").ToUInt32() != 0x08080404u) throw new Exception("ToUInt32");
        if (0x08080404u.ToAddress().ToString() != "8.8.4.4") throw new Exception("ToAddress");
    });

    // ============ CORE 核心解析引擎（MMF + 二分检索 + GB18030） ============

    Run("IpDatabase_ParseNormal", () =>
    {
        var file = Path.Combine(temp, "normal.ip");
        TestDbBuilder.Build(file, TestDbBuilder.DefaultRecords);

        using var db = new IpDatabase().SetFile(file);
        if (db.Count != 3) throw new Exception($"Count={db.Count}");

        var (area, addr) = db.GetAddress("0.0.0.100".ToUInt32IP());
        if (area != "测试省A" || addr != "测试运营商A") throw new Exception($"({area},{addr})");
    });

    Run("IpDatabase_ParseRedirect", () =>
    {
        var file = Path.Combine(temp, "redirect.ip");
        TestDbBuilder.Build(file, TestDbBuilder.DefaultRecords);

        using var db = new IpDatabase().SetFile(file);
        var (area, addr) = db.GetAddress("0.0.2.100".ToUInt32IP());
        if (area != "测试省C" || addr != "测试运营商C") throw new Exception($"({area},{addr})");
    });

    Run("IpDatabase_GetIndexAll", () =>
    {
        var file = Path.Combine(temp, "index.ip");
        TestDbBuilder.Build(file, TestDbBuilder.DefaultRecords);

        using var db = new IpDatabase().SetFile(file);
        for (var i = 0u; i < db.Count; i++)
        {
            var (info, area, addr) = db.GetIndex(i);
            if (area.IsNullOrEmpty() || info.Start == 0 && i > 0) throw new Exception($"idx={i} area={area}");
        }
    });

    Run("IpDatabase_GzFile", () =>
    {
        var file = Path.Combine(temp, "gz.ip");
        var gzFile = Path.Combine(temp, "gz.ip.gz");
        TestDbBuilder.Build(file, TestDbBuilder.DefaultRecords);
        TestDbBuilder.CompressGz(file, gzFile);

        using var db = new IpDatabase().SetFile(gzFile);
        var (area, addr) = db.GetAddress("0.0.1.100".ToUInt32IP());
        if (area != "测试省B" || addr != "测试运营商B") throw new Exception($"({area},{addr})");
    });

    Run("IpDatabase_MultilingualLongText", () =>
    {
        var area = "中国–" + new String('北', 40) + "–São Paulo–القاهرة";
        var file = Path.Combine(temp, "multilingual.ip");
        TestDbBuilder.Build(file, [new TestDbBuilder.DbRecord(0x0B000000u, 0x0B0000FFu, area, "São Paulo", false)]);

        using var db = new IpDatabase().SetFile(file);
        var (text, addr) = db.GetAddress(0x0B000010u);
        if (text != area || addr != "São Paulo") throw new Exception($"({text},{addr})");
    });

    Run("IpDatabase_ReadOnlyFile", () =>
    {
        // 只读容器/沙箱里数据库文件不可写：SetFile 必须回退只读映射，否则初始化阶段直接失败
        var file = Path.Combine(temp, "readonly.ip");
        TestDbBuilder.Build(file, TestDbBuilder.DefaultRecords);

        var attrs = File.GetAttributes(file);
        File.SetAttributes(file, attrs | FileAttributes.ReadOnly);
        try
        {
            using var db = new IpDatabase().SetFile(file);
            var (area, addr) = db.GetAddress("0.0.1.100".ToUInt32IP());
            if (area != "测试省B" || addr != "测试运营商B") throw new Exception($"({area},{addr})");
        }
        finally
        {
            File.SetAttributes(file, attrs);
        }
    });

    Run("Ip_DownloadFailure", () =>
    {
        // 自动下载路径在 AOT 下的可达性：指向必然失败的服务，必须在超时内返回 false 且不抛异常
        var file = Path.Combine(temp, "download", "ip.gz");
        var ip = new Ip { DbFile = file, Server = "http://127.0.0.1:1/ip.gz" };

        // 默认日志会输出下载失败诊断，这里静默以免淹没冒烟结果
        var old = XTrace.Log;
        XTrace.Log = Logger.Null;
        Boolean rs;
        Int64 cost;
        try
        {
            var start = Environment.TickCount64;
            rs = ip.Init();
            cost = Environment.TickCount64 - start;
        }
        finally
        {
            XTrace.Log = old;
        }

        if (rs) throw new Exception("下载不应成功");
        if (cost > 20_000) throw new Exception($"耗时过长 {cost}ms");
    });

    Run("Ip_EncodingUnavailableHint", () =>
    {
        // 编码不可用（InvariantGlobalization/裁剪）时库必须给出可定位的一次性提示，而不是静默返回空
        var field = typeof(Ip).GetField("_encodingWarned", BindingFlags.Static | BindingFlags.NonPublic);
        if (field == null) throw new Exception("找不到 _encodingWarned");
        if (field.FieldType != typeof(Int32)) throw new Exception($"类型={field.FieldType.Name}");
    });

    // ============ API 高层查询封装 ============

    Run("Ip_FullChain", () =>
    {
        var file = Path.Combine(temp, "full.ip");
        TestDbBuilder.Build(file, TestDbBuilder.DefaultRecords);
        TestDbBuilder.Pad(file);

        var ip = new Ip { DbFile = file };
        try
        {
            if (!ip.Init()) throw new Exception("Init=false");

            var (area, addr) = ip.GetAddress("0.0.1.100");
            if (area != "测试省B" || addr != "测试运营商B") throw new Exception($"({area},{addr})");

            var rs = ip.GetAddress(IPAddress.Parse("0.0.2.100"));
            if (rs != "测试省C 测试运营商C") throw new Exception($"rs={rs}");
        }
        finally
        {
            ip.Db?.Dispose();
        }
    });

    Run("Ip_EmptyInput", () =>
    {
        var ip = new Ip();
        var (area, addr) = ip.GetAddress("");
        if (area != "" || addr != "") throw new Exception($"({area},{addr})");
        if (ip.GetAddress((IPAddress)null) != "") throw new Exception("null IPAddress");
    });

    // ============ ONL 在线 IP 对接（JSON 解析，不依赖网络） ============

    Run("OnlineIp_ParseIpApi", () =>
    {
        var json = "{\"status\":\"success\",\"country\":\"United States\",\"regionName\":\"Virginia\",\"city\":\"Ashburn\",\"isp\":\"Google LLC\",\"query\":\"8.8.8.8\"}";
        var (area, addr) = OnlineIp.Parse(json);
        if (area != "United States–Virginia–Ashburn" || addr != "Google LLC") throw new Exception($"({area},{addr})");
    });

    Run("OnlineIp_ParseTencent", () =>
    {
        var json = "{\"status\":0,\"message\":\"query ok\",\"result\":{\"ip\":\"116.234.91.199\",\"location\":{\"lat\":31.23,\"lng\":121.47},\"ad_info\":{\"nation\":\"中国\",\"province\":\"上海市\",\"city\":\"上海市\",\"district\":\"杨浦区\",\"adcode\":310110},\"isp\":\"电信\"}}";
        var (area, addr) = OnlineIp.Parse(json);
        if (area != "中国–上海市–上海市–杨浦区" || addr != "电信") throw new Exception($"({area},{addr})");
    });

    Run("OnlineIp_ParseAmap", () =>
    {
        var json = "{\"status\":\"1\",\"info\":\"OK\",\"province\":\"广东省\",\"city\":\"深圳市\"}";
        var (area, addr) = OnlineIp.Parse(json);
        if (area != "广东省–深圳市" || addr != "") throw new Exception($"({area},{addr})");
    });

    Run("OnlineIp_ParseBaidu", () =>
    {
        var json = "{\"address\":\"CN|北京|北京|None|CHINANET|0|0\",\"content\":{\"address_detail\":{\"province\":\"北京市\",\"city\":\"北京市\"}},\"status\":0}";
        var (area, addr) = OnlineIp.Parse(json);
        if (area != "北京市–北京市" || addr != "CN|北京|北京|None|CHINANET|0|0") throw new Exception($"({area},{addr})");
    });

    Run("OnlineIp_ParseFail", () =>
    {
        var (area, addr) = OnlineIp.Parse("{\"status\":\"fail\",\"message\":\"invalid query\"}");
        if (area != "" || addr != "") throw new Exception($"({area},{addr})");

        (area, addr) = OnlineIp.Parse("not json");
        if (area != "" || addr != "") throw new Exception($"invalid ({area},{addr})");
    });

    Run("OnlineIp_BuildUrl", () =>
    {
        var online = new OnlineIp();
        if (online.BuildUrl("8.8.8.8") != "http://ip-api.com/json/8.8.8.8") throw new Exception("默认");

        online.Server = "https://apis.map.qq.com/ws/location/v1/ip?ip={0}&key={1}";
        online.Key = "mykey";
        if (online.BuildUrl("8.8.8.8") != "https://apis.map.qq.com/ws/location/v1/ip?ip=8.8.8.8&key=mykey") throw new Exception("带Key");
    });

    Run("OnlineIp_CacheHit", () =>
    {
        var cache = new MemoryCache();
        cache.Set("OnlineIp:8.8.8.8", "测试省\t测试运营商", 3600);

        var online = new OnlineIp { Cache = cache, Expire = 3600 };
        var (area, addr) = online.GetAddress("8.8.8.8");
        if (area != "测试省" || addr != "测试运营商") throw new Exception($"({area},{addr})");

        var (area2, addr2) = online.GetAddress("");
        if (area2 != "" || addr2 != "") throw new Exception("空输入");
    });

    // ============ INT 生态集成 ============

    Run("IpResolver_Register", () =>
    {
        IpResolver.Register();
        if (NetHelper.IpResolver is not IpResolver) throw new Exception($"IpResolver={NetHelper.IpResolver?.GetType().Name}");
        if (IpResolver.Online) throw new Exception("Online 默认应为 false");

        // 空输入走容错分支，不触发网络与数据加载
        var rs = NetHelper.IpResolver.GetAddress((IPAddress)null);
        if (rs == null) throw new Exception("null 未返回空串");
    });

    // ============ CORE-5 多数据源适配 ============

    Run("IpCsv_Convert", () =>
    {
        var csvFile = Path.Combine(temp, "dbip-test.csv");
        var dbFile = Path.Combine(temp, "dbip-test.ip");
        File.WriteAllText(csvFile, """
            start_ip,end_ip,country_code,country_name,state_prov,district,city
            0.0.3.0,0.0.3.255,CN,China,Beijing,Beijing,Beijing
            0.0.4.0,0.0.4.255,CN,China,Guangdong,Shenzhen,,Nanshan
            """);

        var count = IpCsv.Convert(csvFile, dbFile);
        if (count != 2) throw new Exception($"count={count}");

        using var db = new IpDatabase().SetFile(dbFile);
        var (area, addr) = db.GetAddress("0.0.3.100".ToUInt32IP());
        if (area != "China–Beijing–Beijing–Beijing" || addr != "") throw new Exception($"({area},{addr})");
    });

    // ============ 运行时多语言 ============

    Run("Localization_PrefixedLog", () =>
    {
        var log = new CapturingLog();
        var oldCulture = Localization.Culture;
        var oldLogCulture = Localization.LogCulture;
        var hasCulture = true;
        try
        {
            // InvariantGlobalization 下具名区域性不可用，此时词表不注册，消息回退英文
            try { Localization.Culture = new CultureInfo("en-US"); } catch (CultureNotFoundException) { hasCulture = false; }
            try { Localization.LogCulture = new CultureInfo("zh-CN"); } catch (CultureNotFoundException) { hasCulture = false; }

            log.InfoPrefixed("[X] ", "IP database: {0}", "x");
            var expected = hasCulture ? "[X] IP数据库：x" : "[X] IP database: x";
            if (log.Last != expected) throw new Exception($"log={log.Last}");

            log.ErrorPrefixed("[X] ", "IP record count: {0:n0}", 5);
            expected = hasCulture ? "[X] IP记录数：5" : "[X] IP record count: 5";
            if (log.Last != expected) throw new Exception($"log={log.Last}");
        }
        finally
        {
            Localization.Culture = oldCulture;
            Localization.LogCulture = oldLogCulture;
        }
    });

    Run("Localization_AllLocales", () =>
    {
        var cultures = new[]
        {
            "zh-Hans", "zh-Hant", "ar", "bn", "cs", "da", "de", "el", "es", "fa", "fi", "fr", "he", "hi",
            "hu", "id", "it", "ja", "ko", "ms", "nb", "nl", "pl", "pt", "ro", "ru", "sv", "th", "tr", "uk", "vi",
            "iw", "in", "no", "mo",
        };
        var oldCulture = Localization.Culture;
        try
        {
            foreach (var name in cultures)
            {
                try { Localization.Culture = new CultureInfo(name); }
                catch (CultureNotFoundException) { continue; }

                var text = Localization.Translate("IP database: {0}", "x");
                if (text == "IP database: x") throw new Exception($"未命中译文：{name}");
            }

            // InvariantGlobalization 下没有任何具名区域性，词表不注册、英文回退，视为通过
        }
        finally
        {
            Localization.Culture = oldCulture;
        }
    });
}
finally
{
    try { Directory.Delete(temp, true); } catch { }
}

var pass = results.Count(r => r.Ok);
var fail = results.Count(r => !r.Ok);
Console.WriteLine($"TOTAL pass={pass} fail={fail}");
foreach (var r in results.Where(r => !r.Ok))
{
    Console.WriteLine($"FAIL {r.Name}: {r.Error}");
}

return fail > 0 ? 1 : 0;

/// <summary>捕获日志消息的测试日志器</summary>
sealed class CapturingLog : ILog
{
    private String _last;

    public Boolean Enable { get; set; } = true;

    public LogLevel Level { get; set; } = LogLevel.All;

    public String Last => _last;

    public void Write(LogLevel level, String format, params Object[] args) => _last = args != null && args.Length > 0 ? String.Format(format, args) : format;

    public void Debug(String format, params Object[] args) => Write(LogLevel.Debug, format, args);

    public void Info(String format, params Object[] args) => Write(LogLevel.Info, format, args);

    public void Warn(String format, params Object[] args) => Write(LogLevel.Warn, format, args);

    public void Error(String format, params Object[] args) => Write(LogLevel.Error, format, args);

    public void Fatal(String format, params Object[] args) => Write(LogLevel.Fatal, format, args);
}
