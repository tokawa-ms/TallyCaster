using System.Windows.Data;
using TallyCaster.App.Mvvm;

namespace TallyCaster.App.Localization;

/// <summary>Bind directly to the current dictionary, even in a detached menu or inactive tab.</summary>
public sealed class LocalizedExtension : Binding
{
    private static readonly Captions Current = new();

    public LocalizedExtension(string key) : base($"[{key}]")
    {
        Mode = BindingMode.OneWay;
        Source = Current;
    }

    internal static void Refresh() => Current.Refresh();

    private sealed class Captions : ObservableObject
    {
        public string this[string key] => UiText.Get(key);

        public void Refresh() => OnPropertyChanged(IndexerName);
    }
}
