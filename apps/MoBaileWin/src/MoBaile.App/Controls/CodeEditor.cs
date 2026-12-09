using DispatcherQueue = Microsoft.UI.Dispatching.DispatcherQueue;
using DispatcherQueueTimer = Microsoft.UI.Dispatching.DispatcherQueueTimer;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using MoBaile.Core.ViewModels;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;
using Windows.UI;
using Windows.UI.Core;

namespace MoBaile.App.Controls;

/// <summary>
/// Editor de Python leve sobre o RichEditBox (sem WebView nem download):
/// <list type="bullet">
/// <item>realce do <see cref="PythonHighlighter"/> com as cores do PyCharm (as mesmas do Mac),
/// refeito 250 ms depois da última tecla, sem mexer no cursor;</item>
/// <item>texto puro: colar tira a formatação; Tab põe 4 espaços (Shift+Tab sai do editor);
/// Enter mantém o recuo e soma 4 depois de ":";</item>
/// <item>o realce entra no histórico como um grupo; Ctrl+Z e Ctrl+Y pulam esses grupos, então
/// desfazer volta texto, e não cor.</item>
/// </list>
/// O texto fica com <c>\n</c> (<see cref="Text"/>); o RichEditBox usa <c>\r</c> por dentro.
/// </summary>
public sealed partial class CodeEditor : UserControl
{
    /// <summary>Acima disto não colore (arquivo de 1 MB fica rápido e legível sem cor).</summary>
    private const int HighlightLimit = 300_000;

    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text), typeof(string), typeof(CodeEditor), new PropertyMetadata(string.Empty, OnTextPropertyChanged));

    public static readonly DependencyProperty IsReadOnlyProperty = DependencyProperty.Register(
        nameof(IsReadOnly), typeof(bool), typeof(CodeEditor), new PropertyMetadata(false, (d, e) => ((CodeEditor)d)._box.IsReadOnly = (bool)e.NewValue));

    private readonly RichEditBox _box;
    private readonly DispatcherQueueTimer _idle;
    private bool _applying;
    private bool _pushing;
    private bool _historyOp;
    private string _current = string.Empty;

    public CodeEditor()
    {
        _box = new RichEditBox
        {
            AcceptsReturn = true,
            TextWrapping = TextWrapping.NoWrap,
            IsSpellCheckEnabled = false,
            IsTextPredictionEnabled = false,
            FontFamily = new FontFamily("Cascadia Mono, Consolas"),
            FontSize = 13,
            DisabledFormattingAccelerators = DisabledFormattingAccelerators.All,
            ClipboardCopyFormat = RichEditClipboardFormat.PlainText,
            SelectionFlyout = null,
            Padding = new Thickness(12, 10, 12, 10),
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(_box, ScrollBarVisibility.Auto);
        ScrollViewer.SetHorizontalScrollMode(_box, ScrollMode.Auto);
        _box.TextChanged += Box_TextChanged;
        _box.SelectionChanged += (_, _) => CaretMoved?.Invoke(this, Caret());
        _box.Paste += Box_Paste;
        _box.PreviewKeyDown += Box_PreviewKeyDown;
        Content = _box;
        _idle = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _idle.Interval = TimeSpan.FromMilliseconds(250);
        _idle.IsRepeating = false;
        _idle.Tick += (_, _) => Highlight();
        ActualThemeChanged += (_, _) => Highlight();
        Loaded += (_, _) => Highlight();
    }

    /// <summary>Texto com <c>\n</c>. Muda a cada tecla (vínculo de duas vias).</summary>
    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    public bool IsReadOnly
    {
        get => (bool)GetValue(IsReadOnlyProperty);
        set => SetValue(IsReadOnlyProperty, value);
    }

    /// <summary>Nome lido pelo Narrador ("Editor de pages/login.py").</summary>
    public string AccessibleName
    {
        get => AutomationProperties.GetName(_box);
        set => AutomationProperties.SetName(_box, value);
    }

    /// <summary>Linha e coluna do cursor (para o rodapé).</summary>
    public event EventHandler<(int Line, int Column)>? CaretMoved;

    public new void Focus(FocusState state) => _box.Focus(state);

    public (int Line, int Column) Caret() => PythonHighlighter.LineColumn(_current, _box.Document.Selection.StartPosition);

    private static void OnTextPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var editor = (CodeEditor)d;
        var text = (string?)e.NewValue ?? string.Empty;
        if (editor._pushing || text == editor._current)
        {
            return;
        }

        editor.Load(text);
    }

    /// <summary>Troca o texto todo (abrir, recarregar, gravar passo): sem histórico de desfazer.</summary>
    private void Load(string text)
    {
        _current = text.ReplaceLineEndings("\n");
        var wasReadOnly = _box.IsReadOnly;
        _applying = true;
        try
        {
            _box.IsReadOnly = false;
            var caret = _box.Document.Selection.StartPosition;
            _box.Document.SetText(TextSetOptions.None, _current.Replace('\n', '\r'));
            var end = Math.Min(caret, _current.Length);
            _box.Document.Selection.SetRange(end, end);
        }
        finally
        {
            _box.IsReadOnly = wasReadOnly;
            _applying = false;
        }

        Highlight();
        _box.Document.ClearUndoRedoHistory();
    }

    private string ReadBox()
    {
        _box.Document.GetText(TextGetOptions.None, out var raw);
        // O RichEditBox sempre termina com um \r a mais (o fim de parágrafo final).
        if (raw.EndsWith('\r'))
        {
            raw = raw[..^1];
        }

        return raw.Replace('\r', '\n');
    }

    private void Box_TextChanged(object sender, RoutedEventArgs e)
    {
        if (_applying)
        {
            return;
        }

        var text = ReadBox();
        if (text == _current)
        {
            return; // só cor mudou
        }

        _current = text;
        _pushing = true;
        try
        {
            Text = text;
        }
        finally
        {
            _pushing = false;
        }

        if (!_historyOp)
        {
            _idle.Stop();
            _idle.Start();
        }
    }

    /// <summary>Colore tudo de novo, num grupo de desfazer, guardando a seleção.</summary>
    private void Highlight()
    {
        _idle.Stop();
        if (_current.Length > HighlightLimit || XamlRoot is null)
        {
            return;
        }

        var scheme = Scheme(ActualTheme == ElementTheme.Dark);
        var doc = _box.Document;
        var wasReadOnly = _box.IsReadOnly;
        _applying = true;
        try
        {
            _box.IsReadOnly = false;
            var (start, end) = (doc.Selection.StartPosition, doc.Selection.EndPosition);
            doc.BatchDisplayUpdates();
            doc.BeginUndoGroup();
            doc.GetRange(0, _current.Length + 1).CharacterFormat.ForegroundColor = scheme.Text;
            foreach (var span in PythonHighlighter.Tokenize(_current))
            {
                doc.GetRange(span.Start, span.Start + span.Length).CharacterFormat.ForegroundColor = scheme.Color(span.Kind);
            }

            doc.EndUndoGroup();
            doc.ApplyDisplayUpdates();
            doc.Selection.SetRange(start, end);
        }
        finally
        {
            _box.IsReadOnly = wasReadOnly;
            _applying = false;
        }
    }

    private async void Box_Paste(object sender, TextControlPasteEventArgs e)
    {
        e.Handled = true;
        if (_box.IsReadOnly)
        {
            return;
        }

        var content = Clipboard.GetContent();
        if (content.Contains(StandardDataFormats.Text))
        {
            var text = await content.GetTextAsync();
            _box.Document.Selection.TypeText(text.ReplaceLineEndings("\r"));
        }
    }

    private void Box_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        var ctrl = IsDown(VirtualKey.Control);
        var shift = IsDown(VirtualKey.Shift);
        if (ctrl && (e.Key == VirtualKey.Z || e.Key == VirtualKey.Y))
        {
            e.Handled = true;
            if (e.Key == VirtualKey.Y || shift)
            {
                Redo();
            }
            else
            {
                Undo();
            }

            return;
        }

        if (_box.IsReadOnly)
        {
            return;
        }

        if (e.Key == VirtualKey.Tab && !shift && !ctrl)
        {
            e.Handled = true;
            _box.Document.Selection.TypeText("    ");
        }
        else if (e.Key == VirtualKey.Enter && !shift && !ctrl)
        {
            e.Handled = true;
            _box.Document.Selection.TypeText("\r" + IndentAfter(_current, _box.Document.Selection.StartPosition));
        }
    }

    /// <summary>Recuo da linha onde está o cursor, mais 4 se ela termina em ":".</summary>
    public static string IndentAfter(string text, int position)
    {
        position = Math.Clamp(position, 0, text.Length);
        var lineStart = position == 0 ? 0 : text.LastIndexOf('\n', position - 1) + 1;
        var line = text[lineStart..position];
        var indent = line.Length - line.TrimStart(' ', '\t').Length;
        var prefix = line[..indent];
        return line.TrimEnd().EndsWith(':') ? prefix + "    " : prefix;
    }

    /// <summary>Desfaz até o texto mudar (os grupos de cor ficam para trás sem custar teclas).</summary>
    private void Undo()
    {
        var changed = false;
        RunHistory(() =>
        {
            for (var i = 0; i < 64 && !changed; i++)
            {
                var before = ReadBox();
                _box.Document.Undo();
                changed = ReadBox() != before;
            }
        });
        if (!changed)
        {
            Highlight(); // só havia grupos de cor: devolve a cor
        }
    }

    /// <summary>Refaz até o texto mudar, e o grupo de cor seguinte também, se houver.</summary>
    private void Redo()
    {
        RunHistory(() =>
        {
            for (var i = 0; i < 64; i++)
            {
                var before = ReadBox();
                _box.Document.Redo();
                if (ReadBox() != before)
                {
                    break;
                }
            }

            var after = ReadBox();
            _box.Document.Redo();
            if (ReadBox() != after)
            {
                _box.Document.Undo(); // era texto: não era para refazer ainda
            }
        });
    }

    private void RunHistory(Action action)
    {
        _historyOp = true;
        try
        {
            action();
        }
        finally
        {
            _historyOp = false;
        }
    }

    private static bool IsDown(VirtualKey key) =>
        Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);

    // ---- Cores do PyCharm (EditorScheme.swift) ----

    private sealed record EditorScheme(
        Color Text, Color Keyword, Color Self, Color String, Color Docstring, Color Comment,
        Color Number, Color Function, Color Decorator, Color Builtin, Color Argument)
    {
        public Color Color(PyToken kind) => kind switch
        {
            PyToken.Keyword => Keyword,
            PyToken.Self => Self,
            PyToken.String => String,
            PyToken.Docstring => Docstring,
            PyToken.Comment => Comment,
            PyToken.Number => Number,
            PyToken.Function => Function,
            PyToken.Decorator => Decorator,
            PyToken.Builtin => Builtin,
            PyToken.Argument => Argument,
            _ => Text,
        };
    }

    private static Color Hex(uint v) => Microsoft.UI.ColorHelper.FromArgb(0xFF, (byte)(v >> 16), (byte)(v >> 8), (byte)v);

    private static readonly EditorScheme Dark = new(
        Hex(0xBCBEC4), Hex(0xCF8E6D), Hex(0x94558D), Hex(0x6AAB73), Hex(0x5F826B), Hex(0x7A7E85),
        Hex(0x2AACB8), Hex(0x56A8F5), Hex(0xB3AE60), Hex(0x8888C6), Hex(0xAA4926));

    private static readonly EditorScheme Light = new(
        Hex(0x080808), Hex(0x0033B3), Hex(0x94558D), Hex(0x067D17), Hex(0x8C8C8C), Hex(0x8C8C8C),
        Hex(0x1750EB), Hex(0x00627A), Hex(0x9E880D), Hex(0x000080), Hex(0x660099));

    private static EditorScheme Scheme(bool dark) => dark ? Dark : Light;
}
