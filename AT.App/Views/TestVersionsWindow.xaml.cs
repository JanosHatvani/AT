using System.IO;
using System.Windows;
using System.Windows.Controls;
using AT.Infrastructure;

namespace AT.App.Views;

/// <summary>Egy mentett teszt korábbi verzióinak listája (idő, mentő gép, lépésszám) visszaállítási lehetőséggel.</summary>
public partial class TestVersionsWindow : Window
{
    private readonly string _testFilePath;
    private readonly string _testName;

    /// <summary>Igaz, ha a felhasználó visszaállított egy verziót (a hívó frissítheti a listát).</summary>
    public bool Restored { get; private set; }

    public TestVersionsWindow(string testFilePath, string testName)
    {
        InitializeComponent();
        _testFilePath = testFilePath;
        _testName = testName;
        TitleText.Text = $"Verziók — {testName}";
        Reload();
    }

    private void Reload()
    {
        var versions = TestVersionStore.List(_testFilePath);
        VersionList.ItemsSource = versions.Select((v, index) => new VersionRow(v, index == 0)).ToList();
        EmptyText.Visibility = versions.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        VersionList.Visibility = versions.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Restore_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string versionPath })
            return;

        var info = TestVersionStore.List(_testFilePath).FirstOrDefault(v => v.FilePath == versionPath);
        var when = info is null ? "" : info.SavedAtUtc.ToLocalTime().ToString("yyyy.MM.dd HH:mm");

        var confirmed = ConfirmDialog.Show(
            this,
            "Verzió visszaállítása",
            $"Visszaállítod a(z) „{_testName}” tesztet erre a verzióra: {when}?\n\nA jelenlegi állapot verzióként megmarad, így később bármikor visszatérhetsz hozzá.",
            confirmButtonText: "Visszaállítás");

        if (!confirmed)
            return;

        try
        {
            TestVersionStore.Restore(_testFilePath, versionPath);
            Restored = true;
            Reload();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"A visszaállítás sikertelen: {ex.Message}", "Verziók", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private sealed class VersionRow
    {
        public VersionRow(TestVersionInfo info, bool isLatest)
        {
            FilePath = info.FilePath;
            WhenText = info.SavedAtUtc.ToLocalTime().ToString("yyyy.MM.dd HH:mm:ss");
            SavedBy = string.IsNullOrWhiteSpace(info.SavedBy) ? "ismeretlen gép" : info.SavedBy!;
            StepCountText = $"{info.StepCount} lépés";
            LatestVisibility = isLatest ? Visibility.Visible : Visibility.Collapsed;
        }

        public string FilePath { get; }
        public string WhenText { get; }
        public string SavedBy { get; }
        public string StepCountText { get; }
        public Visibility LatestVisibility { get; }
    }
}
