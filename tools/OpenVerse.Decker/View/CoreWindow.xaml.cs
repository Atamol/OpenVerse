using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using OpenVerse.Decker.Internal;

namespace OpenVerse.Decker.View;

// The builder leaves out the game's deck rules on purpose, like the limits on copies, class and resurgent cards
public partial class CoreWindow : Window
{
    private bool _closing;

    private bool _hasNewContent;

    private (InternalDeckBuilder Builder, IntroDeckScreen Screen)? _introDecks;

    public CoreWindow()
    {
        InitializeComponent();
        var config = AppConfig.Instance;
        Width = Math.Min(config.WindowWidth ?? Width, SystemParameters.WorkArea.Width);
        Height = Math.Min(config.WindowHeight ?? Height, SystemParameters.WorkArea.Height);
        WindowState = config.Maximized ? WindowState.Maximized : WindowState.Normal;
        SourceInitialized += (_, _) =>
        {
            Theme.PaintTitleBar(this);
            TaskbarIcon.Set(this);
        };
        Focused.IsVisibleChanged += (_, _) => _hasNewContent = true;
        ShowScreen(new StartScreen(this));
    }

    public void ShowScreen(UserControl screen)
    {
        ScreenHost.Content = screen;
        _hasNewContent = true;
    }

    // The screen is reused, so the player finds the place again after editing a copy
    public void ShowIntroDecks(InternalDeckBuilder builder)
    {
        if (_introDecks is not { } last || last.Builder != builder)
        {
            _introDecks = last = (builder, new(this, builder));
        }
        ShowScreen(last.Screen);
    }

    public void ShowFocused(UserControl content)
    {
        Focused.Show(content);
        _hasNewContent = true;
    }

    public void HideFocused() => Focused.Hide();

    public bool HasUnsavedChanges => ScreenHost.Content is DeckEditScreen { HasUnsavedChanges: true };

    protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseLeftButtonDown(e);
        // The second press of a double click must not hit what the first one has just opened
        e.Handled = _hasNewContent && e.ClickCount > 1;
        _hasNewContent = false;
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (Focused.IsVisible)
        {
            if (e.Key == Key.Escape)
            {
                HideFocused();
                e.Handled = true;
            }
        }
        else if (ScreenHost.Content is DeckEditScreen edit)
        {
            e.Handled = edit.Shortcut(e.Key, Keyboard.Modifiers);
        }
        else if (ScreenHost.Content is IntroDeckScreen intro)
        {
            e.Handled = intro.Shortcut(e.Key);
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (!_closing && ScreenHost.Content is DeckEditScreen { HasUnsavedChanges: true } edit)
        {
            e.Cancel = true;
            // The taskbar can close a minimized window, which would hide the question
            WindowState = WindowState == WindowState.Minimized ? WindowState.Normal : WindowState;
            edit.AskToLeave("CloseMessage", "CloseSave", "CloseDiscard", () =>
            {
                _closing = true;
                Close();
            });
            return;
        }

        var config = AppConfig.Instance;
        (config.WindowWidth, config.WindowHeight, config.Maximized) = (RestoreBounds.Width, RestoreBounds.Height, WindowState == WindowState.Maximized);
        try
        {
            config.Save();
        }
        catch (IOException)
        {
            // Losing the window size is not worth an error on exit
        }
    }
}
