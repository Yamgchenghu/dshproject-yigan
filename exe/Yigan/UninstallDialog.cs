using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Yigan;

/// <summary>
/// 卸载选项界面。
///
/// 卸载时把「能删什么」一条条列出来让用户勾选，而不是替用户决定。
/// 每一项都标出实际占用大小，用户能看到删了能腾出多少空间。
///
/// 默认勾选：程序本体（必删）、快捷方式、卸载项。
/// 默认不勾：存档、缓存 —— 删了不可恢复，让用户主动选择。
/// </summary>
public static class UninstallDialog
{
    public sealed class Item
    {
        public string Title;        // 显示名
        public string Detail;       // 路径或说明
        public string Path;         // 要删的路径（文件或目录），可为空
        public bool IsRegistry;     // 是注册表项
        public long Size;           // 字节数
        public bool DefaultCheck;   // 默认是否勾选
        public bool Required;       // 强制删除、不可取消
        public Func<bool> Remove;   // 自定义删除动作
    }

    public sealed class Result
    {
        public bool Confirmed;
        public List<Item> Items = new();
    }

    /// <summary>弹出卸载选项界面。返回 null 表示用户取消。</summary>
    public static Result Show(IReadOnlyList<Item> items)
    {
        var win = new Window
        {
            Title = "卸载 " + Setup.AppName,
            Width = 620,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            ResizeMode = ResizeMode.NoResize,
            Background = new SolidColorBrush(Color.FromRgb(18, 22, 20)),
            WindowStyle = WindowStyle.SingleBorderWindow,
        };
        try { win.Icon = System.Windows.Media.Imaging.BitmapFrame.Create(new Uri("pack://application:,,,/app.ico")); } catch { }

        var root = new StackPanel { Margin = new Thickness(24, 20, 24, 16) };

        root.Children.Add(new TextBlock
        {
            Text = "卸载 " + Setup.AppName,
            FontSize = 19,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Color.FromRgb(235, 242, 238)),
            Margin = new Thickness(0, 0, 0, 6),
        });
        root.Children.Add(new TextBlock
        {
            Text = "选择要删除的内容。取消勾选的项目会被保留。",
            FontSize = 12.5,
            Foreground = new SolidColorBrush(Color.FromRgb(150, 165, 158)),
            Margin = new Thickness(0, 0, 0, 16),
        });

        // ---------- 逐项列出 ----------
        var boxes = new List<(CheckBox Box, Item Item)>();
        foreach (var it in items)
        {
            var card = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(26, 32, 29)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(44, 54, 49)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(14, 11, 14, 11),
                Margin = new Thickness(0, 0, 0, 8),
            };
            var sp = new StackPanel();

            var head = new StackPanel { Orientation = Orientation.Horizontal };
            var cb = new CheckBox
            {
                IsChecked = it.DefaultCheck,
                IsEnabled = !it.Required,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 9, 0),
            };
            head.Children.Add(cb);

            var title = new TextBlock
            {
                Text = it.Title,
                FontSize = 13.5,
                FontWeight = FontWeights.Medium,
                Foreground = new SolidColorBrush(Color.FromRgb(226, 234, 230)),
                VerticalAlignment = VerticalAlignment.Center,
            };
            head.Children.Add(title);

            if (it.Size > 0)
            {
                head.Children.Add(new TextBlock
                {
                    Text = "  " + Human(it.Size),
                    FontSize = 12,
                    Foreground = new SolidColorBrush(Color.FromRgb(120, 140, 132)),
                    VerticalAlignment = VerticalAlignment.Center,
                });
            }
            if (it.Required)
            {
                head.Children.Add(new TextBlock
                {
                    Text = "  （必需）",
                    FontSize = 11.5,
                    Foreground = new SolidColorBrush(Color.FromRgb(120, 140, 132)),
                    VerticalAlignment = VerticalAlignment.Center,
                });
            }
            sp.Children.Add(head);

            if (!string.IsNullOrEmpty(it.Detail))
            {
                sp.Children.Add(new TextBlock
                {
                    Text = it.Detail,
                    FontSize = 11.5,
                    Foreground = new SolidColorBrush(Color.FromRgb(126, 146, 138)),
                    Margin = new Thickness(26, 4, 0, 0),
                    TextWrapping = TextWrapping.Wrap,
                });
            }

            card.Child = sp;
            root.Children.Add(card);
            boxes.Add((cb, it));
        }

        // ---------- 底部：总大小 + 按钮 ----------
        var total = new TextBlock
        {
            FontSize = 12.5,
            Foreground = new SolidColorBrush(Color.FromRgb(150, 165, 158)),
            Margin = new Thickness(2, 6, 0, 14),
        };
        root.Children.Add(total);

        void Refresh()
        {
            long sum = 0;
            foreach (var (box, it) in boxes)
                if (box.IsChecked == true) sum += it.Size;
            total.Text = sum > 0 ? "将释放约 " + Human(sum) : "不会释放额外空间";
        }
        foreach (var (box, _) in boxes)
            box.Checked += (_, _) => Refresh();
        foreach (var (box, _) in boxes)
            box.Unchecked += (_, _) => Refresh();
        Refresh();

        var btns = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
        };

        var cancel = new Button
        {
            Content = "取消",
            Width = 92,
            Height = 32,
            Margin = new Thickness(0, 0, 10, 0),
            Background = new SolidColorBrush(Color.FromRgb(38, 46, 42)),
            Foreground = new SolidColorBrush(Color.FromRgb(210, 220, 215)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(56, 68, 62)),
        };
        var ok = new Button
        {
            Content = "卸载",
            Width = 92,
            Height = 32,
            Background = new SolidColorBrush(Color.FromRgb(168, 56, 48)),
            Foreground = Brushes.White,
            BorderBrush = new SolidColorBrush(Color.FromRgb(200, 78, 68)),
            FontWeight = FontWeights.SemiBold,
        };
        btns.Children.Add(cancel);
        btns.Children.Add(ok);
        root.Children.Add(btns);

        win.Content = root;

        Result result = null;
        cancel.Click += (_, _) => win.Close();
        ok.Click += (_, _) =>
        {
            result = new Result { Confirmed = true };
            foreach (var (box, it) in boxes)
                if (box.IsChecked == true || it.Required) result.Items.Add(it);
            win.Close();
        };

        win.ShowDialog();
        return result;
    }

    private static string Human(long bytes)
    {
        if (bytes < 1024) return bytes + " B";
        if (bytes < 1024 * 1024) return (bytes / 1024.0).ToString("0.0") + " KB";
        if (bytes < 1024L * 1024 * 1024) return (bytes / 1024.0 / 1024.0).ToString("0.0") + " MB";
        return (bytes / 1024.0 / 1024.0 / 1024.0).ToString("0.00") + " GB";
    }

    /// <summary>递归统计目录大小（跳过无权限项）。</summary>
    public static long DirSize(string dir)
    {
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return 0;
        long sum = 0;
        try
        {
            foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
            {
                try { sum += new FileInfo(f).Length; } catch { }
            }
        }
        catch { }
        return sum;
    }
}
