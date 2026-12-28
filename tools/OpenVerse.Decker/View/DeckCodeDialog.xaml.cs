using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using OpenVerse.Common;
using OpenVerse.Decker.Internal;

namespace OpenVerse.Decker.View;

public partial class DeckCodeDialog : UserControl
{
    private readonly CancellationTokenSource _closed = new();

    public event Action? Closed;

    public DeckCodeDialog(int classId, int[] cardIds)
    {
        InitializeComponent();
        UrlBox.Text = DeckUrl.Write(classId, cardIds, I18n.Language[..2]);
        Loaded += (_, _) => CloseButton.Focus();
        Unloaded += (_, _) => _closed.Cancel();
        _ = MakeCode(new(classId, 10, 1, cardIds, null));
    }

    private async Task MakeCode(DeckCodeStore.Entry deck)
    {
        try
        {
            using var codes = await Task.Run(DeckCodes.OfThisPc);
            CodeNote.Text = codes.Host is null ? "" : I18n.Format("DeckCodeAsking", codes.Host);
            var (code, onHost) = await codes.Make(deck, _closed.Token);
            CodeBox.Text = code;
            CodeCopyButton.IsEnabled = true;
            CodeNote.Text = codes.Host is null ? I18n.Text("DeckCodeHere") : I18n.Format(onHost ? "DeckCodeOnHost" : "DeckCodeHostSilent", codes.Host);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception e)
        {
            App.LogError(e);
            CodeNote.Text = I18n.Format("StartFailed", e.Message);
        }
    }

    private void CodeCopyButton_Click(object sender, RoutedEventArgs e) => Copy(CodeBox, CodeCopyButton);

    private void UrlCopyButton_Click(object sender, RoutedEventArgs e) => Copy(UrlBox, UrlCopyButton);

    private void Copy(TextBox box, Button button)
    {
        try
        {
            Clipboard.SetDataObject(box.Text, copy: true);
        }
        catch (ExternalException)
        {
            // Another program has the clipboard open. Ctrl+C can still work a moment later
            box.Focus();
            box.SelectAll();
            return;
        }
        foreach (var other in new[] { CodeCopyButton, UrlCopyButton })
        {
            other.SetResourceReference(ContentProperty, other == button ? "Copied" : "CopyButton");
        }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Closed?.Invoke();
}
