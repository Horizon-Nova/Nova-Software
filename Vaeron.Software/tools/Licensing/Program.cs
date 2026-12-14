using HelixStudio.Licensing;

// 產生一組簽套件的金鑰
var keys = args
    .Where(one => one == "key")
    .Select(_ => Packer.Key(args.ElementAtOrDefault(1) ?? "."))
    .ToList();

keys.ForEach(Console.WriteLine);

// 把一個資料夾打包成簽章過的套件
var packs = args
    .Where(one => one == "pack")
    .Where(_ => args.Length >= 4)
    .Select(_ => Packer.Pack(args[1], args[2], args[3]))
    .ToList();

packs.ForEach(Console.WriteLine);

// 產生一組發工具金鑰的金鑰：跟簽套件那一組分開，簽出來的不能互換
var toolSeals = args
    .Where(one => one == "toolkey-key")
    .Select(_ => Licencer.Key(args.ElementAtOrDefault(1) ?? ".", "toolkey"))
    .ToList();

toolSeals.ForEach(Console.WriteLine);

// 看客戶送來的申請碼裡面是什麼：哪一台電腦、要開哪一支工具
var reads = args
    .Where(one => one == "toolkey-read")
    .Where(_ => args.Length >= 2)
    .Select(_ => Licencer.Read(args[1]))
    .ToList();

reads.ForEach(Console.WriteLine);

// 照申請碼發一把工具金鑰：一定要給到期日
var toolIssues = args
    .Where(one => one == "toolkey")
    .Where(_ => args.Length >= 6)
    .Select(_ => Licencer.Issue(args[1], args[2], args[3], args[4], args[5]))
    .ToList();

toolIssues.ForEach(Console.WriteLine);

// 一件都沒指名，或指名了卻少給值，就印出用法
var done = keys.Count + packs.Count + toolSeals.Count + reads.Count + toolIssues.Count;

Enumerable
    .Repeat($"{Packer.Usage}{Environment.NewLine}{Licencer.Usage}", 1)
    .Where(_ => done == 0)
    .ToList()
    .ForEach(Console.WriteLine);

return Math.Max(0, 1 - done);
