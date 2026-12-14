using System.Text;
using HelixStudio.Package;

Console.OutputEncoding = new UTF8Encoding(false);

// 打包命令列指名的那一個產品，有指名工具就只打那一支工具；停下來的原因照實印出來
try
{
    new Publisher().Publish(args.FirstOrDefault() ?? string.Empty, args.ElementAtOrDefault(1) ?? string.Empty);

    return 0;
}
catch (Exception error)
{
    Console.Error.WriteLine($"打包停下來了：{error.Message}");

    return 1;
}
