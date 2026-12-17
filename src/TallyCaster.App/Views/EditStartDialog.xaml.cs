using System.Windows;
using TallyCaster.App.Localization;
using TallyCaster.Core;

namespace TallyCaster.App.Views;

internal partial class EditStartDialog : Window
{
    private readonly TimeSpan _duration;
    private bool _edited;

    public EditStartDialog(string name, TimeSpan current, TimeSpan duration)
    {
        InitializeComponent();
        _duration = duration;
        Start = current;
        ClipName.Text = name;
        LengthText.Text = UiText.Format("Playlist_Duration", TimeFormat.WithMilliseconds(duration));
        Position.Text = TimeFormat.MinutesSeconds(current);
        Position.TextChanged += (_, _) => _edited = true;
        Position.SelectAll();
    }

    public TimeSpan Start { get; private set; }

    private void OnApply(object sender, RoutedEventArgs e)
    {
        var error = InPoint.TryParse(Position.Text, out var value);
        if (error == InPointError.None) error = InPoint.Validate(value, _duration);
        if (error != InPointError.None)
        {
            Error.Text = UiText.Describe(error, _duration);
            Position.Focus();
            Position.SelectAll();
            return;
        }

        // Leave a frame-accurate preview selection intact if the displayed whole seconds were not edited.
        if (_edited) Start = value;
        DialogResult = true;
    }
}
