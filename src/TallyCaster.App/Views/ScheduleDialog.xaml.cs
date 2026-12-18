using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using TallyCaster.App.Localization;

namespace TallyCaster.App.Views;

internal partial class ScheduleDialog : Window
{
    public ScheduleDialog(string clip, string destination)
    {
        InitializeComponent();
        ClipName.Text = clip;
        Destination.Text = destination;
        var initial = DateTime.Now.AddMinutes(5);
        StartDate.SelectedDate = initial.Date;
        string[] numbers = [.. Enumerable.Range(0, 60).Select(i => i.ToString("D2", CultureInfo.InvariantCulture))];
        Hour.ItemsSource = numbers[..24];
        Minute.ItemsSource = Second.ItemsSource = numbers;
        Hour.SelectedIndex = initial.Hour;
        Minute.SelectedIndex = initial.Minute;
        Second.SelectedIndex = 0;
    }

    public DateTimeOffset Start { get; private set; }

    private void OnDateError(object sender, DatePickerDateValidationErrorEventArgs e)
    {
        StartDate.SelectedDate = null;
        Error.Text = UiText.Get("Schedule_Invalid");
    }

    private void OnApply(object sender, RoutedEventArgs e)
    {
        if (StartDate.SelectedDate is not { } date || Hour.SelectedIndex < 0 || Minute.SelectedIndex < 0 ||
            Second.SelectedIndex < 0 || ResolveStart(date, Hour.SelectedIndex, Minute.SelectedIndex,
                Second.SelectedIndex, TimeProvider.System) is not { } start)
        {
            Error.Text = UiText.Get("Schedule_Invalid");
            return;
        }

        Start = start;
        DialogResult = true;
    }

    internal static DateTimeOffset? ResolveStart(DateTime date, int hour, int minute, int second, TimeProvider clock)
    {
        var local = new DateTime(date.Year, date.Month, date.Day, hour, minute, second, DateTimeKind.Unspecified);
        // Never guess which occurrence the operator meant during a daylight-saving transition.
        var zone = clock.LocalTimeZone;
        if (zone.IsInvalidTime(local) || zone.IsAmbiguousTime(local)) return null;
        var utc = TimeZoneInfo.ConvertTimeToUtc(local, zone);
        return utc > clock.GetUtcNow() ? utc : null;
    }
}
