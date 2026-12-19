using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Shapes;

namespace AT.App.Views;

/// <summary>Rövid bevezető az első indításkor (és a Súgó oldalról bármikor megnyitható).</summary>
public partial class OnboardingWindow : Window
{
    private static readonly (string Title, string Body)[] Pages =
    {
        ("Üdvözöl az AT Studio",
         "Webes, Windows asztali és Android mobil teszteket állíthatsz össze, futtathatsz és ütemezhetsz — programozás nélkül.\n\n" +
         "Ez a rövid bevezető 5 lépésben megmutatja, hol találsz mindent. Bármikor kihagyhatod, és a Súgó oldalon újra megnyithatod."),

        ("1. Teszt összeállítása",
         "Az oldalsávban válaszd a Web tesztelés, Windows desktop vagy Mobil modult.\n\n" +
         "• Adj nevet a tesztnek, majd az „Új lépés” űrlapon válassz műveletet (például Navigálás, Kattintás, Szöveg beírás, Ellenőrzés) és add hozzá.\n" +
         "• Az „Elem-kereső” gomb megmutatja az elemek azonosítóit, a „Felvétel” pedig a böngészőben végzett kattintásaidat lépésekké alakítja.\n" +
         "• A változók ({{név}}) minden futásnál új értéket adhatnak, például egyedi e-mail címet."),

        ("2. Futtatás és hibakeresés",
         "A Futtatás gomb (F5) lefuttatja a tesztet, a lépések mellett látod az eredményt.\n\n" +
         "• A ● jellel töréspontot tehetsz egy lépésre, az „Innentől” és „Eddig” gombokkal részleteket futtathatsz.\n" +
         "• Futás közben a főablak a tálcára megy, és a jobb alsó sarokban kis ablak mutatja a haladást, szünet és leállítás gombbal.\n" +
         "• A hibás lépéseknél képernyőkép és hibaüzenet segít, a riportot HTML-ben vagy PDF-ben mentheted."),

        ("3. Újrahasznosítás: makrók és csomagok",
         "• A Makrók oldalon közös lépéssorozatokat (például Bejelentkezés) hozhatsz létre, amelyeket bármelyik tesztbe behívhatsz.\n" +
         "• A Tesztcsomagok több tesztet futtatnak egymás után.\n" +
         "• Az Előzményekben megtalálod a korábbi futásokat, és onnan újra is indíthatod őket (akár csak a hibás lépéstől)."),

        ("4. Ütemezés és értesítés",
         "Az Ütemezett feladatok oldalon teszteket és csomagokat időzíthetsz óránként, naponta, hetente vagy havonta. Az ütemezett futás csak akkor indul, ha az AT Studio nyitva van.\n\n" +
         "A Beállításokban megadhatsz e-mail értesítést (például Gmail alkalmazásjelszóval), mentési mappákat és a képernyőkép-módot.\n\n" +
         "A munkád 10 másodpercenként automatikusan piszkozatba kerül: összeomlás után az alkalmazás felajánlja a visszatöltést.\n\n" +
         "A teljes leírást a Súgó oldalon találod (oldalsáv, vagy F1).")
    };

    private int _index;

    private OnboardingWindow()
    {
        InitializeComponent();
        BuildDots();
        ShowPage();
    }

    private static string FlagPath => System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AT Studio", "onboarding-done");

    /// <summary>Első indításkor megnyitja a bevezetőt (egyszer), utána megjegyzi, hogy lefutott.</summary>
    public static void ShowIfFirstRun(Window? owner)
    {
        try
        {
            if (File.Exists(FlagPath)) return;
        }
        catch { return; }

        ShowTour(owner);
    }

    public static void ShowTour(Window? owner)
    {
        var window = new OnboardingWindow();
        if (owner != null && owner.IsVisible) window.Owner = owner;
        window.ShowDialog();
        MarkDone();
    }

    private static void MarkDone()
    {
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(FlagPath)!);
            File.WriteAllText(FlagPath, DateTime.Now.ToString("O"));
        }
        catch { /* a bevezető ismétlődhet, de ez nem hiba */ }
    }

    private void BuildDots()
    {
        DotsPanel.Children.Clear();
        for (var i = 0; i < Pages.Length; i++)
            DotsPanel.Children.Add(new Ellipse { Width = 8, Height = 8, Margin = new Thickness(4, 0, 4, 0) });
    }

    private void ShowPage()
    {
        var (title, body) = Pages[_index];
        TitleText.Text = title;
        BodyText.Text = body;
        StepCounterText.Text = $"{_index + 1} / {Pages.Length}";

        var accent = TryFindResource("Brush.Accent") as Brush ?? Brushes.SteelBlue;
        var muted = TryFindResource("Brush.Border") as Brush ?? Brushes.LightGray;
        for (var i = 0; i < DotsPanel.Children.Count; i++)
            ((Ellipse)DotsPanel.Children[i]).Fill = i == _index ? accent : muted;

        BackButton.Visibility = _index == 0 ? Visibility.Hidden : Visibility.Visible;
        SkipButton.Visibility = _index == Pages.Length - 1 ? Visibility.Hidden : Visibility.Visible;
        NextButton.Content = _index == Pages.Length - 1 ? "Kezdjük!" : "Tovább";
    }

    private void Next_Click(object sender, RoutedEventArgs e)
    {
        if (_index >= Pages.Length - 1) { Close(); return; }
        _index++;
        ShowPage();
    }

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        if (_index == 0) return;
        _index--;
        ShowPage();
    }

    private void Skip_Click(object sender, RoutedEventArgs e) => Close();
}
