using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using ClassPilot.Core.Infrastructure;

namespace ClassPilot.Views;

/// <summary>v1.9.5：自愿捐赠页。不在启动时弹窗，不设付费墙；收款码可由作者随包内置或放到数据目录覆盖。</summary>
public partial class DonateWindow : Window
{
    /// <summary>
    /// v1.16：捐赠素材文件夹（%APPDATA%\ClassPilot\donate）。「支持 ClassPilot」页面优先从这里读取收款码/留言/配图，
    /// 文件夹为空或缺少某项时回退到程序内置的 Assets\Donate；它不是缓存或日志目录，删空也不影响任何功能。
    /// </summary>
    public static string DonateDir => Path.Combine(AppPaths.Root, "donate");

    public const string ReadmeFileName = "说明.txt";

    private const string ReadmeContent =
        "ClassPilot 捐赠素材文件夹\r\n" +
        "==========================\r\n\r\n" +
        "这个文件夹用来放「支持 ClassPilot」页面（设置 → 支持开发 → 打开支持页面）会展示的图片和留言。\r\n" +
        "放在这里的文件会优先于程序内置素材显示；文件夹为空时，支持页直接使用程序内置的收款码和配图，不影响任何功能。\r\n\r\n" +
        "可以放这些文件（文件名不区分大小写）：\r\n" +
        "1. wechat.png  —— 微信收款码图片（也识别 weixin / wepay / 微信 开头的图片）\r\n" +
        "2. alipay.png  —— 支付宝收款码图片（也识别 zhifubao / 支付宝 开头的图片）\r\n" +
        "3. message.txt —— 自定义留言（纯文本，UTF-8），会显示在支持页开头的卡片里\r\n" +
        "4. 其他图片（png / jpg / jpeg）—— 最多取 2 张作为支持页底部的配图\r\n\r\n" +
        "说明：\r\n" +
        "- 图片建议使用正方形收款码，支持页会按比例缩放显示。\r\n" +
        "- 不需要在这里放任何东西；只有想更换支持页素材时才需要。\r\n" +
        "- 捐赠完全自愿，与软件功能无关。\r\n";

    private static readonly string[] Phrases =
    {
        "给CP作者和大肥鱼喂一盆白米饭吧，求求了！！TAT",
        "真心感谢你支持ClassPilot呀！！",
        "我去了这波你要是捐赠了我直接感谢你全家好吧！",
        "钱来！钱来！钱来！钱来！钱来！钱来！钱来！",
        "伟大的开源精神、伟大的共产主义万岁！！"
    };

    public DonateWindow()
    {
        InitializeComponent();
        try
        {
            EnsureDonateFolder();
            PhraseText.Text = Phrases[Random.Shared.Next(Phrases.Length)];
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            LoadQr("wechat", WeChatQr, WeChatMissing, used);
            LoadQr("alipay", AlipayQr, AlipayMissing, used);
            LoadMemes(used);
            var message = Path.Combine(DonateDir, "message.txt");
            if (File.Exists(message))
            {
                var text = File.ReadAllText(message).Trim();
                if (!string.IsNullOrWhiteSpace(text))
                {
                    MessageText.Text = text;
                    MessageText.Visibility = Visibility.Visible;
                }
            }
            MissingHint.Visibility = WeChatQr.Visibility == Visibility.Visible || AlipayQr.Visibility == Visibility.Visible
                ? Visibility.Collapsed
                : Visibility.Visible;
        }
        catch (Exception ex)
        {
            Log.Warn($"加载捐赠页失败：{ex.Message}");
        }
    }

    private static void LoadQr(string name, Image image, TextBlock missing, HashSet<string> used)
    {
        var aliases = name == "wechat"
            ? new[] { "wechat", "weixin", "wepay", "微信" }
            : new[] { "alipay", "zhifubao", "支付宝" };
        foreach (var dir in ImageDirs())
        {
            if (!Directory.Exists(dir)) continue;
            var candidates = Directory.EnumerateFiles(dir)
                .Where(p => IsImage(p))
                .Where(p => aliases.Any(a => Path.GetFileName(p).Contains(a, StringComparison.OrdinalIgnoreCase)))
                .OrderByDescending(p => Path.GetFileName(p).StartsWith(name, StringComparison.OrdinalIgnoreCase))
                .ThenBy(p => p)
                .ToArray();
            foreach (var path in candidates)
            {
                if (TryLoadImage(path, image))
                {
                    missing.Visibility = Visibility.Collapsed;
                    used.Add(path);
                    return;
                }
            }
        }
        image.Visibility = Visibility.Collapsed;
        missing.Visibility = Visibility.Visible;
    }

    private void LoadMemes(HashSet<string> used)
    {
        var paths = ImageDirs()
            .Where(Directory.Exists)
            .SelectMany(dir => Directory.EnumerateFiles(dir).Where(IsImage))
            .Where(p => !used.Contains(p))
            .OrderBy(p => p)
            .Take(2)
            .ToArray();
        var images = new[] { Meme1, Meme2 };
        var loaded = 0;
        foreach (var path in paths)
        {
            if (loaded >= 2) break;
            if (TryLoadImage(path, images[loaded])) loaded++;
        }
        MemePanel.Visibility = loaded > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (loaded < 1) return;
        if (loaded < 2) Meme2.Visibility = Visibility.Collapsed;
    }

    private static IEnumerable<string> ImageDirs()
    {
        yield return DonateDir;
        yield return Path.Combine(AppPaths.AppBaseDir, "Assets", "Donate");
    }

    private static bool IsImage(string path) =>
        path.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase);

    private static bool TryLoadImage(string path, Image image)
    {
        try
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.UriSource = new Uri(path, UriKind.Absolute);
            bitmap.EndInit();
            bitmap.Freeze();
            image.Source = bitmap;
            image.Visibility = Visibility.Visible;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void OnOpenFolder(object sender, RoutedEventArgs e)
    {
        OpenDonateFolder(this);
    }

    /// <summary>确保捐赠素材文件夹存在；首次创建时写入一份说明文件（已存在则不覆盖），打开后不再是空白目录。</summary>
    public static string EnsureDonateFolder()
    {
        Directory.CreateDirectory(DonateDir);
        try
        {
            var readme = Path.Combine(DonateDir, ReadmeFileName);
            if (!File.Exists(readme))
                File.WriteAllText(readme, ReadmeContent, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"写入捐赠素材说明文件失败：{ex.Message}");
        }
        return DonateDir;
    }

    /// <summary>打开捐赠素材文件夹（设置页「支持开发」与支持页按钮共用同一实现）。</summary>
    public static void OpenDonateFolder(Window? owner = null)
    {
        try
        {
            var dir = EnsureDonateFolder();
            Process.Start(new ProcessStartInfo { FileName = dir, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            var message = $"打开失败：{ex.Message}\n\n目录：{DonateDir}";
            if (owner is not null)
                MessageBox.Show(owner, message, "支持 ClassPilot", MessageBoxButton.OK, MessageBoxImage.Warning);
            else
                MessageBox.Show(message, "支持 ClassPilot", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();
}
