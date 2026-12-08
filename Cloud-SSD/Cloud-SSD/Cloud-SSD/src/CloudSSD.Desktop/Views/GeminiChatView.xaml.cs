using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using CloudSSD.Desktop.ViewModels;

namespace CloudSSD.Desktop.Views;

public partial class GeminiChatView : UserControl
{
    private GeminiChatViewModel? _vm;

    public GeminiChatView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Attach(DataContext as GeminiChatViewModel);
        Unloaded += (_, _) => Attach(null);
        Loaded += (_, _) => Attach(DataContext as GeminiChatViewModel);
    }

    private void Attach(GeminiChatViewModel? vm)
    {
        if (ReferenceEquals(_vm, vm)) return;
        if (_vm != null)
        {
            _vm.Messages.CollectionChanged -= OnMessagesChanged;
            _vm.PropertyChanged -= OnVmPropertyChanged;
        }
        _vm = vm;
        if (_vm != null)
        {
            _vm.Messages.CollectionChanged += OnMessagesChanged;
            _vm.PropertyChanged += OnVmPropertyChanged;
            ScrollToEndSoon(force: true);
        }
    }

    private void OnMessagesChanged(object? sender, NotifyCollectionChangedEventArgs e) => ScrollToEndSoon(force: true);

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        // While an answer is being written the view follows it, unless the user has scrolled up to read.
        if (e.PropertyName is nameof(GeminiChatViewModel.LiveText) or nameof(GeminiChatViewModel.LiveStatus))
            ScrollToEndSoon(force: false);
        else if (e.PropertyName is nameof(GeminiChatViewModel.ShowLive))
            ScrollToEndSoon(force: true);
    }

    private void ScrollToEndSoon(bool force)
    {
        var nearEnd = ChatScroll.VerticalOffset >= ChatScroll.ScrollableHeight - 80;
        if (!force && !nearEnd) return;
        // After layout: the new text has no height yet at the moment the property changes.
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => ChatScroll.ScrollToEnd()));
    }

    private void OnPromptKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None && DataContext is GeminiChatViewModel vm)
        {
            e.Handled = true;
            if (vm.SendPromptCommand.CanExecute(null))
                vm.SendPromptCommand.Execute(null);
        }
    }
}
