using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace NkHubNative.Views;

/// <summary>账号分组管理：改名（整组迁移）、删除（可选连账号）。</summary>
public partial class AccountsView
{
    // ---- 分组管理 ----
    void BtnGroups_Click(object sender, RoutedEventArgs e)
    {
        GroupOverlay.Visibility = Visibility.Visible;
        BuildGroupList();
    }

    void BtnGroupsClose_Click(object sender, RoutedEventArgs e) =>
        GroupOverlay.Visibility = Visibility.Collapsed;

    void BuildGroupList()
    {
        GroupListHost.Children.Clear();

        // 各分组账号数（取全量账号，不受搜索/筛选影响）
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        var json = Api.Get("/api/accounts?group=all&q=");
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrEmpty(json) ? "[]" : json);
            foreach (var it in doc.RootElement.EnumerateArray())
            {
                string g = it.TryGetProperty("group", out var gv) && gv.ValueKind == JsonValueKind.String
                    ? gv.GetString() ?? "" : "";
                if (g.Length == 0) continue;
                counts[g] = counts.TryGetValue(g, out var n) ? n + 1 : 1;
            }
        }
        catch (Exception ex) { Diag.Warn("分组统计失败: " + ex.Message); }

        foreach (var g in _groups)
        {
            int n = counts.TryGetValue(g, out var c) ? c : 0;
            GroupListHost.Children.Add(GroupRow(g, n));
        }

        if (_groups.Count == 0)
            GroupListHost.Children.Add(new TextBlock
            {
                Text = "还没有分组",
                FontSize = 12,
                Foreground = (Brush)FindResource("Text3Brush"),
                Margin = new Thickness(2, 8, 0, 0),
            });
    }

    FrameworkElement GroupRow(string group, int count)
    {
        var box = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };

        var top = new Grid();
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var title = new TextBlock
        {
            Text = $"{group}（{count} 个账号）",
            FontSize = 13,
            FontWeight = FontWeights.Bold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(title, 0);
        top.Children.Add(title);

        var delBtn = new Button
        {
            Content = "删除分组",
            Style = (Style)FindResource("MiniButton"),
            Margin = new Thickness(6, 0, 0, 0),
        };
        delBtn.Click += (_, _) => DeleteGroup(group, count);
        Grid.SetColumn(delBtn, 1);
        top.Children.Add(delBtn);
        box.Children.Add(top);

        var edit = new Grid { Margin = new Thickness(0, 6, 0, 0) };
        edit.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        edit.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var input = new TextBox
        {
            Text = group,
            Height = 30,
            FontSize = 12,
            Padding = new Thickness(8, 0, 8, 0),
            VerticalContentAlignment = VerticalAlignment.Center,
            BorderBrush = (Brush)FindResource("LineBrush"),
            BorderThickness = new Thickness(1),
        };
        Grid.SetColumn(input, 0);
        edit.Children.Add(input);

        var rename = new Button
        {
            Content = "改名",
            Style = (Style)FindResource("MiniButton"),
            Margin = new Thickness(6, 0, 0, 0),
        };
        rename.Click += (_, _) => RenameGroup(group, input.Text.Trim());
        Grid.SetColumn(rename, 1);
        edit.Children.Add(rename);
        box.Children.Add(edit);

        return new Border
        {
            BorderBrush = (Brush)FindResource("Rule2Brush"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(0, 0, 0, 10),
            Child = box,
        };
    }

    void RenameGroup(string from, string to)
    {
        if (to.Length == 0) { Msg("新分组名不能为空"); return; }
        if (to == from) return;
        if (_groups.Contains(to) && to != from)
        {
            Msg("已经有同名分组了");
            return;
        }

        var resp = Api.PostJson("/api/accounts/group/rename", new { from, to });
        Msg(Api.MessageOf(resp) is { Length: > 0 } m ? m : (Api.OkOf(resp) ? "已改名" : "改名失败"));
        LoadGroups();
        LoadAccounts();
        BuildGroupList();
    }

    void DeleteGroup(string group, int count)
    {
        var choice = MessageBox.Show(Window.GetWindow(this)!,
            $"删除分组「{group}」？\n\n是：连 {count} 个账号一起删\n否：只删分组，账号移到「未分组」\n取消：不删",
            "删除分组", MessageBoxButton.YesNoCancel, MessageBoxImage.Warning);
        if (choice == MessageBoxResult.Cancel) return;

        bool withAccounts = choice == MessageBoxResult.Yes;
        var resp = Api.PostJson("/api/accounts/group/delete", new { group, withAccounts });
        Msg(Api.MessageOf(resp) is { Length: > 0 } m ? m : "已删除");
        LoadGroups();
        LoadAccounts();
        BuildGroupList();
    }
}

/// <summary>占位桥（保留扩展点，当前不用）。</summary>
public sealed class Bridge
{
    public Bridge(object owner) { }
}
