using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

namespace NkHubNative.Views;

/// <summary>货架：登记世界号（报文里只有内部世界 ID，这里手填游戏里显示的世界号）。</summary>
public partial class ShelvesView
{
    ShelfLine? _worldEdit;

    void EditWorld_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.Tag is not ShelfLine line) return;
        _worldEdit = line;
        WorldHint.Text = $"内部世界 ID：{line.WorldId}" +
                         (line.WorldNo > 0 ? $"，当前推测 {line.WorldNo} 号" : "，还没有世界号") +
                         $"\n位置：{line.Where}";
        WorldInput.Text = line.WorldNo > 0 ? line.WorldNo.ToString() : "";
        WorldOverlay.Visibility = Visibility.Visible;
        WorldInput.Focus();
    }

    void WorldCancel_Click(object sender, RoutedEventArgs e) =>
        WorldOverlay.Visibility = Visibility.Collapsed;

    void WorldSave_Click(object sender, RoutedEventArgs e)
    {
        if (_worldEdit == null) { WorldOverlay.Visibility = Visibility.Collapsed; return; }
        if (!int.TryParse(WorldInput.Text.Trim(), out var num) || num < 1 || num > 999)
        {
            Msg("世界号要填 1~999 的数字");
            return;
        }

        var resp = Api.PostJson("/api/worldmap/set", new
        {
            worldId = _worldEdit.WorldId,
            number = num,
        });
        Msg(Api.MessageOf(resp) is { Length: > 0 } m ? m : (Api.OkOf(resp) ? "已保存世界号" : "保存失败"));
        WorldOverlay.Visibility = Visibility.Collapsed;
        Load();
    }
}
