/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Rendering;
using SiaFlasher.Models;
using SiaFlasher.Services;
using SiaFlasher.ViewModels;

namespace SiaFlasher.Controls;

/// <summary>
/// Текстовое поле журнала на AvaloniaEdit (как редактор в SiaEdit): выделение и
/// копирование мышью, перенос строк, вертикальная прокрутка и цветовые метки строк.
/// </summary>
public sealed class LogTextEditor : TextEditor
{
    private readonly LogColorizer _colorizer = new();
    private readonly List<LogLineViewModel> _snapshot = new();
    private readonly MenuItem _copyItem;
    private readonly MenuItem _selectAllItem;

    /// <summary>Наследовать шаблон и стили TextEditor из темы AvaloniaEdit.</summary>
    protected override Type StyleKeyOverride => typeof(TextEditor);

    public LogTextEditor()
    {
        IsReadOnly = true;
        ShowLineNumbers = false;
        WordWrap = true;
        HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled;
        VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto;
        TextArea.TextView.LineTransformers.Add(_colorizer);
        ApplyThemeColors();

        _copyItem = new MenuItem { Header = Localization.T("editor.copy") };
        _copyItem.Click += (_, _) => _ = CopySelectionAsync();
        _selectAllItem = new MenuItem { Header = Localization.T("editor.select_all") };
        _selectAllItem.Click += (_, _) => SelectAllText();
        var menu = new ContextMenu { Items = { _copyItem, _selectAllItem } };
        menu.Opening += (_, _) =>
        {
            _copyItem.Header = Localization.T("editor.copy");
            _selectAllItem.Header = Localization.T("editor.select_all");
        };
        ContextMenu = menu;

        // Ctrl+C и Ctrl+A работают и в режиме только для чтения, и без системного меню.
        AddHandler(KeyDownEvent, OnEditorKeyDown, RoutingStrategies.Tunnel);
    }

    /// <summary>Обновить текст журнала из коллекции строк; при autoScroll — вниз.</summary>
    public void SetLines(IEnumerable<LogLineViewModel> lines, bool autoScroll)
    {
        _snapshot.Clear();
        _snapshot.AddRange(lines);
        _colorizer.SetLines(_snapshot);

        var sb = new StringBuilder();
        for (var i = 0; i < _snapshot.Count; i++)
        {
            var line = _snapshot[i];
            var text = (line.Text ?? "").Replace("\r", "").Replace("\n", " ");
            if (i > 0)
            {
                sb.Append('\n');
            }

            sb.Append(line.Time).Append("  ").Append(text);
        }

        var next = sb.ToString();
        if (!string.Equals(Text, next, StringComparison.Ordinal))
        {
            Text = next;
        }

        if (autoScroll)
        {
            Dispatcher.UIThread.Post(ScrollToEndSafely, DispatcherPriority.Background);
        }
    }

    /// <summary>Перерисовать цвета строк после смены темы или маски IP.</summary>
    public void RefreshColors()
    {
        ApplyThemeColors();
        TextArea.TextView.Redraw();
    }

    public async Task<bool> CopySelectionAsync()
    {
        var selected = SelectedText;
        if (string.IsNullOrEmpty(selected))
        {
            return false;
        }

        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is null)
        {
            return false;
        }

        try
        {
            await clipboard.SetTextAsync(selected);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public void SelectAllText()
    {
        if (Document is null || Document.TextLength <= 0)
        {
            return;
        }

        Focus();
        TextArea.Selection = Selection.Create(TextArea, 0, Document.TextLength);
    }

    private void OnEditorKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.C)
        {
            _ = CopySelectionAsync();
            e.Handled = true;
        }
        else if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.A)
        {
            SelectAllText();
            e.Handled = true;
        }
    }

    private void ApplyThemeColors()
    {
        var resources = Application.Current?.Resources;
        if (resources?["FlSelectionBrush"] is IBrush selection)
        {
            TextArea.SelectionBrush = selection;
        }

        if (resources?["FlTextBrush"] is IBrush foreground)
        {
            TextArea.SelectionForeground = foreground;
        }
    }

    public void ScrollToEndSafely()
    {
        try
        {
            var lineCount = Document?.LineCount ?? 0;
            if (lineCount <= 0)
            {
                return;
            }

            // Прокрутка к последней непустой строке: пустой хвост после перевода
            // строки уводит внутреннюю прокрутку AvaloniaEdit за пределы текста.
            var last = Document!.GetLineByNumber(lineCount);
            if (lineCount > 1 && last.Length == 0)
            {
                last = Document.GetLineByNumber(lineCount - 1);
            }

            ScrollToLine(last.LineNumber);
        }
        catch
        {
            // прокрутка могла ещё не рассчитаться
        }
    }

    private sealed class LogColorizer : DocumentColorizingTransformer
    {
        private IReadOnlyList<LogLineViewModel> _lines = Array.Empty<LogLineViewModel>();

        public void SetLines(IReadOnlyList<LogLineViewModel> lines) => _lines = lines;

        protected override void ColorizeLine(DocumentLine line)
        {
            var index = line.LineNumber - 1;
            if (index < 0 || index >= _lines.Count || line.Length <= 0)
            {
                return;
            }

            // Время «чч:мм:сс» — приглушённым цветом, текст строки — цветом её вида.
            var timeEnd = Math.Min(line.EndOffset, line.Offset + 8);
            if (timeEnd > line.Offset)
            {
                ChangeLinePart(line.Offset, timeEnd, element =>
                    element.TextRunProperties.SetForegroundBrush(Brush("FlMutedBrush")));
            }

            var textStart = Math.Min(line.EndOffset, line.Offset + Math.Min(10, line.Length));
            if (textStart >= line.EndOffset)
            {
                return;
            }

            var kind = _lines[index].Kind;
            var kindBrush = KindBrush(kind);
            var bold = kind is LogKind.Error or LogKind.Success or LogKind.Ip or LogKind.Warning;
            ChangeLinePart(textStart, line.EndOffset, element =>
            {
                if (kindBrush is not null)
                {
                    element.TextRunProperties.SetForegroundBrush(kindBrush);
                }

                if (bold)
                {
                    var family = Application.Current?.Resources["FlMonoFont"] as FontFamily ?? FontFamily.Default;
                    element.TextRunProperties.SetTypeface(new Typeface(family, FontStyle.Normal, FontWeight.SemiBold));
                }
            });
        }

        private static IBrush? KindBrush(LogKind kind) => kind switch
        {
            LogKind.System => Brush("FlBlueBrush"),
            LogKind.Success => Brush("FlGreenBrush"),
            LogKind.Warning => Brush("FlWarnBrush"),
            LogKind.Error => Brush("FlAlarmBrush"),
            LogKind.Ip => Brush("FlAccentBrush"),
            _ => Brush("FlTextBrush"),
        };

        private static IBrush? Brush(string key) => Application.Current?.Resources[key] as IBrush;
    }
}
