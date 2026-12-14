using System.ComponentModel;
using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using HelixStudio.Licensing;

namespace HelixStudio.Package;

/// <summary>打包一個產品：它的工具套件、每一版（自帶 .NET、混淆過）、每一版一個安裝檔；指名工具時只打那一支工具的套件</summary>
/// <remarks>
/// 產品用哪支程式、帶哪幾支工具、要哪幾把私鑰照 products\{產品}\product.json；這個去處（Desktop）只屬於它的值與打包檔在 products\{產品}\Desktop\：
/// installer.json（AppId、名稱、埠、資料庫服務、出哪幾版）、{產品}.iss（安裝檔腳本）、obfuscar.xml（混淆設定）。
/// 位置照 Directory.Build.props（Package.csproj 寫進組件）：私鑰在專案外；外部檔案照 tools\Setup\vendor.json 驗過，不連網。
/// out\release\{產品}\Desktop\{產品}-{版本}\{版}\          交給客戶的整個產品
/// out\release\{產品}\Desktop\{工具}-{版本}\{Windows 版本}\  只打一支工具時交給客戶的套件
/// out\compile\{產品的程式}\Release\{.NET}\{CPU}\publish\     每一版自帶 .NET 的發佈
/// out\compile\Package\obj\{產品}\                         這個產品打包途中的暫存，不交出去
/// out\compile\Package\obj\pg\、tools\、nuget\              解開的 PostgreSQL、打包工具與打包用的套件，每個產品共用
/// </remarks>
public class Publisher
{
    #region 發佈一個產品

    /// <summary>打包一個產品，或只打它的一支工具</summary>
    /// <param name="product">products 底下的哪一格（例：HelixStudio）</param>
    /// <param name="tool">只打哪一支工具：src 底下的資料夾名稱（例：VNCSCP）；空的就打包整個產品</param>
    public void Publish(string product, string tool)
    {
        // 工作區、這個去處（deploy 底下的這一格）與這個產品的值
        var root = Metadata("WorkspaceRoot");
        var here = Metadata("DeployFolder");
        var deploy = Path.GetFileName(here);
        var home = Path.Combine(root, "products", product);
        var productFile = Path.Combine(home, "product.json");

        if (!File.Exists(productFile))
        {
            throw new InvalidOperationException(
                $"沒有「{product}」這個產品。可以發佈的有："
                + string.Join("、", Directory.EnumerateDirectories(Path.Combine(root, "products")).Where(one => File.Exists(Path.Combine(one, "product.json"))).Select(Path.GetFileName))
                + $"。用法：dotnet run --project deploy/{deploy} -- HelixStudio");
        }

        var p = JsonSerializer.Deserialize<ProductItem>(File.ReadAllText(productFile), Json)!;

        // 這個產品部署到這個去處用哪支程式建，與只屬於它的打包檔
        if (!p.Deploy.TryGetValue(deploy, out var source))
        {
            throw new InvalidOperationException($"{productFile} 的 deploy 沒有 {deploy}：這個產品不部署到這裡。");
        }

        var mine = Path.Combine(home, deploy);
        var d = JsonSerializer.Deserialize<InstallerItem>(File.ReadAllText(Path.Combine(mine, "installer.json")), Json)!;

        // 一格程式的專案檔：資料夾裡跟資料夾同名的那一個（例：src/VNCSCP/VNCSCP.csproj）
        var projectOf = (string folder) => Path.Combine(root, folder, $"{Path.GetFileName(folder)}.csproj");

        // 這次要打的工具：沒指名就是產品宣告的每一個外掛，指名了就只有那一支
        var tools = p.Plugins
            .Where(one => tool.Length == 0 || Path.GetFileName(one).Equals(tool, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (tools.Count == 0)
        {
            throw new InvalidOperationException(
                $"{product} 沒有「{tool}」這支工具。可以只打的有："
                + string.Join("、", p.Plugins.Select(Path.GetFileName))
                + $"。用法：dotnet run --project deploy/{deploy} -- {product} VNCSCP");
        }

        var list = JsonSerializer.Deserialize<VendorList>(File.ReadAllText(Metadata("VendorList")), Json)!;
        var vendor = Metadata("VendorFolder");
        var feed = Path.Combine(vendor, list.Nuget);
        var shared = Metadata("WorkFolder");
        var build = Path.Combine(shared, product);
        var keys = Path.Combine(Metadata("KeyFolder"), product);
        var secret = Path.Combine(keys, "signing.pem");

        // 簽章私鑰：宣告要 signing 才打包，只看在不在。正式私鑰在專案外、不下載、不產生，開發用的那一把也不拿來代替
        if (!p.Keys.Contains("signing") || !File.Exists(secret))
        {
            throw new InvalidOperationException(
                $"找不到 {secret}。正式簽章私鑰請向 RuanLuojie 索取，放到 {keys}\\（product.json 的 keys 要有 signing）");
        }

        // 離線倉庫：每一個外部檔案都在、都是 vendor.json 記的那一個；不對就停（建置一次方案，環境準備會補齊）
        list.Files.ForEach(one =>
        {
            var path = Path.Combine(vendor, one.Path);

            if (!File.Exists(path))
            {
                throw new InvalidOperationException($"缺 {path}：先建置一次方案，環境準備會下載並驗證。");
            }

            using var reading = File.OpenRead(path);

            if (!Convert.ToHexString(SHA256.HashData(reading)).Equals(one.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"{path} 跟 vendor.json 記的檢查碼不同：刪掉它再建置一次方案，環境準備會重新下載。");
            }
        });

        if (!Directory.Exists(feed))
        {
            throw new InvalidOperationException($"缺 {feed}：先建置一次方案，環境準備會收集 NuGet 離線套件。");
        }

        // 混淆器與 Inno Setup：從離線倉庫的套件解開；版本換了才重新解
        var obfuscarVersion = Metadata("Obfuscar");
        var innoVersion = Metadata("InnoSetup");
        var obfuscar = Path.Combine(shared, "tools", "obfuscar");
        var inno = Path.Combine(shared, "tools", "innosetup");
        var iscc = Path.Combine(inno, "tools", "ISCC.exe");

        new[]
            {
                (Folder: obfuscar, Version: obfuscarVersion, Package: Path.Combine(feed, $"obfuscar.globaltool.{obfuscarVersion}.nupkg")),
                (Folder: inno, Version: innoVersion, Package: Path.Combine(feed, $"tools.innosetup.{innoVersion}.nupkg")),
            }
            .Where(one => !File.Exists(Path.Combine(one.Folder, ".version")) || File.ReadAllText(Path.Combine(one.Folder, ".version")).Trim() != one.Version)
            .ToList()
            .ForEach(one =>
            {
                if (!File.Exists(one.Package))
                {
                    throw new InvalidOperationException($"缺 {one.Package}：先建置一次方案，環境準備會收集 NuGet 離線套件。");
                }

                if (Directory.Exists(one.Folder))
                {
                    Directory.Delete(one.Folder, true);
                }

                ZipFile.ExtractToDirectory(one.Package, one.Folder);
                File.WriteAllText(Path.Combine(one.Folder, ".version"), one.Version);
            });

        // NuGet 只從離線倉庫拿，裝進它自己的套件資料夾：不連 nuget.org，也不用這台電腦的快取
        Environment.SetEnvironmentVariable("NUGET_PACKAGES", Path.Combine(shared, "nuget"));

        // 從 dotnet run 或 Visual Studio 帶進來的 MSBuild 環境變數會讓這裡叫的 dotnet 用錯 MSBuild：拿掉
        Environment.GetEnvironmentVariables().Keys.Cast<string>()
            .Where(one => one.StartsWith("MSBuild", StringComparison.OrdinalIgnoreCase))
            .ToList()
            .ForEach(one => Environment.SetEnvironmentVariable(one, null));

        // 每一版的發佈放在哪：照 Directory.Build.props 給這支程式的輸出位置（out\compile\{程式}\Release\{.NET}\{CPU}\publish\），只打一支工具時用不到
        var program = projectOf(source);
        var publishes = d.Editions.Where(_ => tool.Length == 0)
            .ToDictionary(one => one.Label, one => Property(program, "PublishDir", "Configuration=Release", $"TargetFramework={one.Fw}", $"RuntimeIdentifier={one.Rid}", "SelfContained=true"));

        // 這一台發佈出來、正開著的這個產品鎖著檔案：關掉
        Process.GetProcessesByName(Path.GetFileName(source))
            .Where(one =>
            {
                try
                {
                    return publishes.Values.Any(folder => $"{one.MainModule?.FileName}".StartsWith(folder, StringComparison.OrdinalIgnoreCase));
                }
                catch (Win32Exception)
                {
                    return false;
                }
            })
            .ToList()
            .ForEach(one => one.Kill(true));

        // 只重做這個產品自己的輸出；另一個產品的發佈留著。只打一支工具時，其他工具的中間檔與產品的發佈也留著
        publishes.Values.Append(build).Where(one => tool.Length == 0 && Directory.Exists(one)).ToList()
            .ForEach(one => Directory.Delete(one, true));

        var releases = Path.Combine(Metadata("ReleaseFolder"), product, deploy);
        var named = new Regex($"^{Regex.Escape(product)}-\\d");

        Enumerable.Repeat(releases, 1).Where(one => tool.Length == 0 && Directory.Exists(one))
            .SelectMany(one => Directory.EnumerateDirectories(one, $"{product}-*"))
            .Where(one => named.IsMatch(Path.GetFileName(one)))
            .ToList()
            .ForEach(one => Directory.Delete(one, true));

        // 每一版的 PostgreSQL：zip 裡只取 bin、lib、share；解開一次，zip 換了才重解（只打一支工具時用不到）
        d.Editions.Where(_ => tool.Length == 0).Select(one => one.Pg).Distinct().ToList().ForEach(pg =>
        {
            var f = list.Files.First(one => one.Id == pg);
            var target = Path.Combine(shared, "pg", pg);
            var stamp = Path.Combine(target, ".sha256");

            if (File.Exists(stamp) && File.ReadAllText(stamp).Trim() == f.Sha256)
            {
                return;
            }

            Console.WriteLine($"解開 {f.Path}");

            if (Directory.Exists(target))
            {
                Directory.Delete(target, true);
            }

            using (var zip = ZipFile.OpenRead(Path.Combine(vendor, f.Path)))
            {
                zip.Entries
                    .Where(one => Regex.IsMatch(one.FullName, "^pgsql/(bin|lib|share)/") && one.Name.Length > 0)
                    .ToList()
                    .ForEach(one =>
                    {
                        var into = Path.Combine(target, one.FullName);

                        Directory.CreateDirectory(Path.GetDirectoryName(into)!);
                        one.ExtractToFile(into, true);
                    });
            }

            File.WriteAllText(stamp, f.Sha256);
        });

        // 工具套件：每一種 .NET 一份，用那一種 .NET 的版本給的 Windows 命名；平台不收另一種 .NET 的套件
        foreach (var fw in d.Editions.Select(one => one.Fw).Distinct().Order(StringComparer.Ordinal))
        {
            var os = Regex.Replace(d.Editions.First(one => one.Fw == fw).Label, "-x(64|32)$", string.Empty);

            // 每支工具自己的專案檔寫了它編給哪幾種 .NET；沒編這一種的，這一種 Windows 就沒有它
            foreach (var t in tools.Where(one => XDocument.Load(projectOf(one)).Descendants()
                .Where(node => node.Name.LocalName is "TargetFramework" or "TargetFrameworks")
                .SelectMany(node => node.Value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                .Contains(fw)))
            {
                var project = projectOf(t);
                var folder = Path.GetDirectoryName(project)!;

                Run("dotnet", "build", project, "-c", "Release", "-f", fw, "--nologo", "--source", feed, "-p:PrepareEnvironment=false");

                var manifest = JsonNode.Parse(File.ReadAllText(Path.Combine(folder, "manifest.json")))!.AsObject();
                var stage = Path.Combine(build, "stage", os, $"{manifest["name"]}");

                // 上一次留下的同一支工具先清掉，舊的圖不會混進來
                if (Directory.Exists(stage))
                {
                    Directory.Delete(stage, true);
                }

                Directory.CreateDirectory(stage);
                File.Copy(Path.Combine(Property(project, "TargetDir", "Configuration=Release", $"TargetFramework={fw}"), $"{manifest["entry"]}"), Path.Combine(stage, $"{manifest["entry"]}"), true);

                // 操作說明的圖片跟著工具走
                var guide = Path.Combine(folder, "guide");

                Enumerable.Repeat(guide, 1).Where(Directory.Exists)
                    .SelectMany(one => Directory.EnumerateFiles(one, "*", SearchOption.AllDirectories))
                    .ToList()
                    .ForEach(one =>
                    {
                        var into = Path.Combine(stage, "guide", Path.GetRelativePath(guide, one));

                        Directory.CreateDirectory(Path.GetDirectoryName(into)!);
                        File.Copy(one, into, true);
                    });

                // 說明檔寫上這份是給哪一種 .NET 的
                manifest.Remove("runtime");
                manifest["runtime"] = Regex.Replace(fw, @"^(net\d+).*$", "$1");
                File.WriteAllText(Path.Combine(stage, "manifest.json"), manifest.ToJsonString(Indented), new UTF8Encoding(false));

                var package = Path.Combine(build, "packages", os, $"{manifest["name"]}-{manifest["version"]}-{os}.stpkg");

                Console.WriteLine(Packer.Pack(stage, package, secret));

                // 只打這一支工具時，套件直接交出去：out\release\{產品}\Desktop\{工具}-{版本}\{Windows 版本}\
                Enumerable.Repeat(Path.Combine(releases, $"{manifest["name"]}-{manifest["version"]}", os), 1)
                    .Where(_ => tool.Length > 0)
                    .ToList()
                    .ForEach(one =>
                    {
                        Directory.CreateDirectory(one);
                        File.Copy(package, Path.Combine(one, Path.GetFileName(package)), true);
                        Console.WriteLine($"OK: {Path.Combine(one, Path.GetFileName(package))}");
                    });
            }
        }

        // 每一版的安裝檔：只打一支工具時不做
        foreach (var e in d.Editions.Where(_ => tool.Length == 0))
        {
            var os = Regex.Replace(e.Label, "-x(64|32)$", string.Empty);
            var dist = publishes[e.Label];
            var obf = Path.Combine(build, "obfuscated", e.Label);
            var project = program;

            // 自帶 .NET 的發佈：.NET 執行環境跟著這一版走，不靠這台電腦裝了什麼
            Run("dotnet", "restore", project, "-r", e.Rid, "-p:SelfContained=true", "--nologo", "--source", feed);
            Run("dotnet", "publish", project, "-c", "Release", "-f", e.Fw, "-r", e.Rid, "--self-contained", "true", "--no-restore", "--nologo", "-p:PrepareEnvironment=false");

            // 混淆主程式；自帶 .NET 的發佈資料夾裡有它參考的每一個組件
            var xml = XDocument.Load(Path.Combine(mine, "obfuscar.xml"));
            var obfuscarRoot = xml.Root!;

            obfuscarRoot.Elements("Var").First(one => (string?)one.Attribute("name") == "InPath").SetAttributeValue("value", dist);
            obfuscarRoot.Elements("Var").First(one => (string?)one.Attribute("name") == "OutPath").SetAttributeValue("value", obf);
            obfuscarRoot.Elements("AssemblySearchPath").Skip(1).ToList().ForEach(one => one.Remove());
            obfuscarRoot.Elements("AssemblySearchPath").First().SetAttributeValue("path", dist);

            var config = Path.Combine(build, $"obfuscar-{e.Label}.xml");

            Directory.CreateDirectory(build);

            using (var writer = new StreamWriter(config, false, new UTF8Encoding(true)))
            {
                xml.Save(writer);
            }

            Run("dotnet", Path.Combine(obfuscar, "tools", "net10.0", "any", "GlobalTools.dll"), config);

            // 換掉沒混淆的 dll；pdb 會洩漏原本的名字；appsettings.json 會帶密碼，安裝檔會在那台電腦寫一份
            var distDll = Path.Combine(dist, "HelixStudio.dll");

            File.Copy(Path.Combine(obf, "HelixStudio.dll"), distDll, true);
            File.Delete(Path.Combine(dist, "HelixStudio.pdb"));
            File.Delete(Path.Combine(dist, "appsettings.json"));

            if (File.Exists(Path.Combine(dist, "appsettings.json")))
            {
                throw new InvalidOperationException($"{e.Label} 還帶著 appsettings.json");
            }

            // 第三方授權要求它們的聲明跟著軟體走；使用者授權合約跟著每一份走
            Directory.EnumerateFiles(Path.Combine(here, "legal")).ToList()
                .ForEach(one => File.Copy(one, Path.Combine(dist, Path.GetFileName(one)), true));

            // 關卡：交出去的 dll 是混淆過的那一份，受保護的型別名稱一個都沒留下，也沒有嵌進開發用的公鑰
            if (new FileInfo(distDll).Length != new FileInfo(Path.Combine(obf, "HelixStudio.dll")).Length)
            {
                throw new InvalidOperationException($"{e.Label} 的 HelixStudio.dll 不是混淆過的那一份");
            }

            var text = Encoding.Latin1.GetString(File.ReadAllBytes(distDll));

            d.ObfuscationGate.Where(text.Contains).ToList()
                .ForEach(one => throw new InvalidOperationException($"{e.Label} 還看得到沒混淆的型別名稱「{one}」"));

            // 開發用簽章公鑰：Debug 版才嵌的那一份資源不能在，這台電腦的開發用公鑰也不能出現在 dll 裡任何地方
            using (var pe = new PEReader(File.OpenRead(distDll)))
            {
                var metadata = pe.GetMetadataReader();

                if (metadata.ManifestResources.Select(one => metadata.GetString(metadata.GetManifestResource(one).Name)).Contains(DevKey))
                {
                    throw new InvalidOperationException($"{e.Label} 的 HelixStudio.dll 嵌著開發用簽章公鑰（資源 {DevKey}）：發佈一定要用 Release 組態");
                }
            }

            var devPublicKey = Path.Combine(Metadata("DevKeyFolder"), "signing-public.txt");

            if (File.Exists(devPublicKey) && text.Contains(File.ReadAllText(devPublicKey).Trim()))
            {
                throw new InvalidOperationException($"{e.Label} 的 HelixStudio.dll 裡有開發用簽章公鑰（{devPublicKey}）：發佈出去的平台只能信正式公鑰");
            }

            // 這一版要裝的 VC++ 執行元件
            var redists = Path.Combine(build, "redist", e.Label);

            Directory.CreateDirectory(redists);
            e.Redists.ForEach(one =>
            {
                var from = Path.Combine(vendor, list.Files.First(two => two.Id == one).Path);

                File.Copy(from, Path.Combine(redists, Path.GetFileName(from)), true);
            });

            // 安裝檔
            var version = FileVersionInfo.GetVersionInfo(Path.Combine(dist, "HelixStudio.exe")).ProductVersion;
            var release = Path.Combine(releases, $"{product}-{version}", e.Label);

            Run(iscc, "/Q", $"/O{release}", $"/F{product}-{version}-{e.Label}-Setup",
                $"/DAppId={d.AppId}", $"/DAppName={d.AppName}", $"/DInstallFolder={d.InstallFolder}", $"/DDataFolder={d.DataFolder}",
                $"/DService={d.Service}", $"/DPort={d.Port}", $"/DIcon={Path.Combine(Path.GetDirectoryName(project)!, "Assets", "HelixStudio_icon.ico")}",
                $"/DLegal={Path.Combine(here, "legal")}", $"/DMessages={Path.Combine(here, "ChineseTraditional.isl")}", $"/DArch={e.Arch}", $"/DMinOs={e.MinOs}", $"/DDist={dist}", $"/DPg={Path.Combine(shared, "pg", e.Pg, "pgsql")}",
                $"/DRedists={redists}", $"/DNeedKb={e.NeedKb}", $"/DDatabaseVersion={d.DatabaseVersion}", $"/DDatabase={Metadata("DatabaseFolder")}",
                Path.Combine(mine, $"{product}.iss"));

            // 工具套件放在安裝檔旁邊，客戶照授權匯入
            Directory.EnumerateFiles(Path.Combine(build, "packages", os), "*.stpkg").ToList()
                .ForEach(one => File.Copy(one, Path.Combine(release, Path.GetFileName(one)), true));
        }

        // 交給客戶的每一個檔（只打一支工具時上面已經印過）
        Enumerable.Repeat(releases, 1).Where(_ => tool.Length == 0)
            .SelectMany(one => Directory.EnumerateDirectories(one, $"{product}-*"))
            .Where(one => named.IsMatch(Path.GetFileName(one)))
            .SelectMany(one => Directory.EnumerateFiles(one, "*", SearchOption.AllDirectories))
            .ToList()
            .ForEach(one => Console.WriteLine($"OK: {one}"));
    }

    #endregion

    #region 對照

    /// <summary>Debug 版嵌進開發用簽章公鑰時用的資源名稱；發佈出去的 dll 不能有它</summary>
    private const string DevKey = "DevPackageKey";

    /// <summary>讀 json：欄位名稱不分大小寫</summary>
    private static JsonSerializerOptions Json { get; } = new() { PropertyNameCaseInsensitive = true };

    /// <summary>寫說明檔：縮排，中文照原樣寫</summary>
    private static JsonSerializerOptions Indented { get; } = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>Package.csproj 寫進組件的一個值（位置照 Directory.Build.props）</summary>
    /// <param name="key">哪一個</param>
    private static string Metadata(string key) =>
        typeof(Publisher).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(one => one.Key == key).Value!;

    /// <summary>一支程式的專案在這組屬性下某一個 MSBuild 屬性的值（例：輸出到哪個資料夾）；只讀專案檔，不建置</summary>
    /// <param name="project">專案檔</param>
    /// <param name="name">屬性名稱</param>
    /// <param name="properties">這次建置會帶的屬性，每一個寫成 名稱=值</param>
    private static string Property(string project, string name, params string[] properties)
    {
        var start = new ProcessStartInfo("dotnet") { UseShellExecute = false, RedirectStandardOutput = true, StandardOutputEncoding = Encoding.UTF8 };

        new[] { "msbuild", project, "-nologo", $"-getProperty:{name}" }.Concat(properties.Select(one => $"-p:{one}")).ToList().ForEach(start.ArgumentList.Add);

        using var process = Process.Start(start)!;

        var value = process.StandardOutput.ReadToEnd().Trim();

        process.WaitForExit();

        if (process.ExitCode != 0 || value.Length == 0)
        {
            throw new InvalidOperationException($"讀不到 {Path.GetFileName(project)} 的 {name}（結束碼 {process.ExitCode}）：{value}");
        }

        return Path.GetFullPath(value);
    }

    /// <summary>執行一支程式並等它結束，輸出照印；結束碼不是 0 就停</summary>
    /// <param name="file">程式</param>
    /// <param name="arguments">參數，每一個各自一格，不必自己加引號</param>
    private static void Run(string file, params string[] arguments)
    {
        var start = new ProcessStartInfo(file) { UseShellExecute = false };

        arguments.ToList().ForEach(start.ArgumentList.Add);

        using var process = Process.Start(start)!;

        process.WaitForExit();

        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"{Path.GetFileName(file)} {arguments.FirstOrDefault()} 失敗（結束碼 {process.ExitCode}）");
        }
    }

    #endregion

    #region 模型

    /// <summary>products\{產品}\product.json：一個產品（這裡用得到的幾欄）</summary>
    public class ProductItem
    {
        /// <summary>部署到哪幾個去處：deploy 底下的資料夾名對到拿 src 底下哪支程式來建（專案檔跟資料夾同名）</summary>
        public Dictionary<string, string> Deploy { get; set; } = [];

        /// <summary>跟著產品出去的外掛：每一支工具在哪一格</summary>
        public List<string> Plugins { get; set; } = [];

        /// <summary>要哪幾把私鑰：專案外私鑰資料夾的 {產品}\{名字}.pem</summary>
        public List<string> Keys { get; set; } = [];
    }

    /// <summary>products\{產品}\Desktop\installer.json：只有這個產品做成安裝檔時用的值</summary>
    public class InstallerItem
    {
        /// <summary>安裝檔的 AppId；定了就不換</summary>
        public string AppId { get; set; } = string.Empty;

        /// <summary>「新增或移除程式」與開始功能表上的名字</summary>
        public string AppName { get; set; } = string.Empty;

        /// <summary>裝在 Program Files 底下的資料夾名</summary>
        public string InstallFolder { get; set; } = string.Empty;

        /// <summary>ProgramData 底下的資料夾名</summary>
        public string DataFolder { get; set; } = string.Empty;

        /// <summary>資料庫服務的名字</summary>
        public string Service { get; set; } = string.Empty;

        /// <summary>資料庫聽的埠</summary>
        public int Port { get; set; }

        /// <summary>混淆後不能再看得到的型別名稱</summary>
        public List<string> ObfuscationGate { get; set; } = [];

        /// <summary>資料庫結構是哪一版定的：哪一版改了 sql 的結構就寫那一版；安裝時跟這台電腦記下的不一樣，就刪掉舊的資料庫照 init.sql 重建</summary>
        public string DatabaseVersion { get; set; } = string.Empty;

        /// <summary>每一版</summary>
        public List<EditionItem> Editions { get; set; } = [];
    }

    /// <summary>一個產品的一版</summary>
    public class EditionItem
    {
        /// <summary>版的名字：Win10-11-x64 這類</summary>
        public string Label { get; set; } = string.Empty;

        /// <summary>目標 .NET</summary>
        public string Fw { get; set; } = string.Empty;

        /// <summary>發佈給哪一種 Windows 與 CPU</summary>
        public string Rid { get; set; } = string.Empty;

        /// <summary>安裝檔的 x64 或 x86</summary>
        public string Arch { get; set; } = string.Empty;

        /// <summary>最低 Windows 版本</summary>
        public string MinOs { get; set; } = string.Empty;

        /// <summary>帶哪一個 PostgreSQL（vendor.json 的代號）</summary>
        public string Pg { get; set; } = string.Empty;

        /// <summary>帶哪幾個 VC++ 執行元件（vendor.json 的代號）</summary>
        public List<string> Redists { get; set; } = [];

        /// <summary>Windows 7 要先有的系統更新；沒有就是空的</summary>
        public string NeedKb { get; set; } = string.Empty;
    }

    /// <summary>tools\Setup\vendor.json：打包要用的外部檔案</summary>
    public class VendorList
    {
        /// <summary>每一個外部檔案</summary>
        public List<VendorFile> Files { get; set; } = [];

        /// <summary>NuGet 離線套件放在外部檔案資料夾底下的哪一個資料夾</summary>
        public string Nuget { get; set; } = string.Empty;
    }

    /// <summary>一個外部檔案</summary>
    public class VendorFile
    {
        /// <summary>代號</summary>
        public string Id { get; set; } = string.Empty;

        /// <summary>給人看的名字</summary>
        public string Name { get; set; } = string.Empty;

        /// <summary>放在外部檔案資料夾底下的哪裡</summary>
        public string Path { get; set; } = string.Empty;

        /// <summary>檢查碼</summary>
        public string Sha256 { get; set; } = string.Empty;

        /// <summary>從哪裡下載</summary>
        public string Source { get; set; } = string.Empty;
    }

    #endregion
}
