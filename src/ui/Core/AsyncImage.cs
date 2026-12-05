using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;

namespace NkHubNative;

/// <summary>
/// 异步加载远程图标（/icon/xxx.png）。绑定 Url 属性即可，内部带内存缓存。
/// 直接给 Image.Source 绑字符串时，BitmapImage 的下载可能赶不上首帧渲染，
/// 所以这里显式下载字节再解码，失败时回落 no_icon。
/// </summary>
public sealed class AsyncImage : Image
{
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(6) };
    static readonly Dictionary<string, BitmapImage?> Cache = new();

    public static readonly DependencyProperty UrlProperty = DependencyProperty.Register(
        nameof(Url), typeof(string), typeof(AsyncImage),
        new PropertyMetadata("", OnUrlChanged));

    public string Url
    {
        get => (string)GetValue(UrlProperty);
        set => SetValue(UrlProperty, value);
    }

    static void OnUrlChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not AsyncImage img) return;
        var url = e.NewValue as string ?? "";
        if (url.Length == 0) { img.Source = null; return; }

        if (Cache.TryGetValue(url, out var cached)) { img.Source = cached; return; }

        img.Source = null;
        _ = Task.Run(async () =>
        {
            var bmp = await Download(url);
            lock (Cache) Cache[url] = bmp;
            if (bmp != null)
                img.Dispatcher.BeginInvoke(new Action(() => img.Source = bmp));
        });
    }

    static async Task<BitmapImage?> Download(string url)
    {
        try
        {
            var bytes = await Http.GetByteArrayAsync(url);
            using var ms = new MemoryStream(bytes);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch (Exception ex)
        {
            Diag.Warn("图标加载失败 " + url + ": " + ex.Message);
            return null;
        }
    }
}
