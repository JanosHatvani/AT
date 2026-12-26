using System.Collections.ObjectModel;
using System.Windows;
using AT.App.Models;
using AT.App.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AT.App.ViewModels;

public sealed partial class MainViewModel : ObservableObject
{
    private readonly INavigationService _navigationService;
    private readonly INotificationService _notificationService;
    private readonly IAndroidSdkInstallerService _androidSdkInstallerService;

    [ObservableProperty]
    private ObservableObject? currentViewModel;

    public ObservableCollection<ToastMessage> Toasts => _notificationService.Toasts;

    public IRelayCommand<Type> NavigateCommand { get; }

    // ===================== TÁLCAGOMB: FUTÁS KÖZBENI HALADÁS =====================
    // A Windows tálcán az AT Studio gombja mutatja a futó tesztek haladását (zöld sáv, hibánál piros).

    public System.Windows.Shell.TaskbarItemProgressState TaskbarProgressState
    {
        get
        {
            var progress = RunProgressService.Instance;
            if (!progress.HasActive)
                return System.Windows.Shell.TaskbarItemProgressState.None;

            return progress.AnyFailed
                ? System.Windows.Shell.TaskbarItemProgressState.Error
                : System.Windows.Shell.TaskbarItemProgressState.Normal;
        }
    }

    public double TaskbarProgressValue => RunProgressService.Instance.OverallFraction;

    public string TaskbarDescription => RunProgressService.Instance.Summary;

    // Az oldalsáv állapota: kinyitva (ikon + felirat) vagy összecsukva (csak ikonok).
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SidebarWidth))]
    private bool isSidebarExpanded = true;

    public GridLength SidebarWidth => new(IsSidebarExpanded ? 190 : 68);

    [RelayCommand]
    private void ToggleSidebar() => IsSidebarExpanded = !IsSidebarExpanded;

    public bool IsDashboardActive => CurrentViewModel is DashboardViewModel;
    public bool IsWebActive => CurrentViewModel is WebTestViewModel;
    public bool IsDesktopActive => CurrentViewModel is DesktopTestViewModel;
    public bool IsMobileActive => CurrentViewModel is MobileTestViewModel;
    public bool IsSavedTestsActive => CurrentViewModel is SavedTestsViewModel;
    public bool IsTestPacksActive => CurrentViewModel is TestPacksViewModel;
    public bool IsMacrosActive => CurrentViewModel is MacrosViewModel;
    public bool IsSearchActive => CurrentViewModel is SearchViewModel;
    public bool IsElementCatalogActive => CurrentViewModel is ElementCatalogViewModel;
    public bool IsCorrectionActive => CurrentViewModel is CorrectionViewModel;
    public bool IsElementGroupsActive => CurrentViewModel is ElementGroupsViewModel;
    public bool IsHistoryActive => CurrentViewModel is HistoryViewModel;
    public bool IsScheduledTasksActive => CurrentViewModel is ScheduledTasksViewModel;
    public bool IsSettingsActive => CurrentViewModel is SettingsViewModel;
    public bool IsHelpActive => CurrentViewModel is HelpViewModel;

    public MainViewModel(
        INavigationService navigationService,
        INotificationService notificationService,
        IAndroidSdkInstallerService androidSdkInstallerService)
    {
        _navigationService = navigationService;
        _notificationService = notificationService;
        _androidSdkInstallerService = androidSdkInstallerService;

        _navigationService.CurrentViewModelChanged += OnCurrentViewModelChanged;
        RunProgressService.Instance.Changed += (_, _) =>
        {
            OnPropertyChanged(nameof(TaskbarProgressState));
            OnPropertyChanged(nameof(TaskbarProgressValue));
            OnPropertyChanged(nameof(TaskbarDescription));
        };
        NavigateCommand = new RelayCommand<Type>(OnNavigateRequested);

        _navigationService.NavigateTo<DashboardViewModel>();
    }

    /// <summary>
    /// A NavigateCommand belépési pontja — a Mobil (Android) nézetre navigálás ELŐTT
    /// ellenőrzi, van-e telepített Android SDK. Ha nincs, egy dialógusban megkérdezi a
    /// felhasználót, szeretné-e most telepíteni (lásd AndroidSdkSetupWindow). A navigáció
    /// MINDKÉT esetben megtörténik (a felhasználó "Nem"-et is választhat) — a Mobil nézet
    /// saját maga jelzi (lásd MobileTestViewModel.IsAndroidSdkMissing), ha SDK nélkül,
    /// korlátozott állapotban van.
    /// </summary>
    private void OnNavigateRequested(Type? targetViewModelType)
    {
        if (targetViewModelType is null)
            return;

        if (targetViewModelType == typeof(MobileTestViewModel) && !_androidSdkInstallerService.IsInstalled())
        {
            // A dialógus modális — a hívás itt blokkol, amíg a felhasználó dönt/végez a
            // telepítéssel (vagy elutasítja). Ez szándékos: a navigáció csak ezután történik,
            // hogy a Mobil nézet már a friss SDK-állapotot lássa (SdkRootOverride-frissítés).
            AT.App.Views.AndroidSdkSetupWindow.Show(System.Windows.Application.Current.MainWindow, _androidSdkInstallerService);
        }

        _navigationService.NavigateTo(targetViewModelType);
    }

    private void OnCurrentViewModelChanged(object? sender, ObservableObject viewModel)
    {
        CurrentViewModel = viewModel;

        OnPropertyChanged(nameof(IsDashboardActive));
        OnPropertyChanged(nameof(IsWebActive));
        OnPropertyChanged(nameof(IsDesktopActive));
        OnPropertyChanged(nameof(IsMobileActive));
        OnPropertyChanged(nameof(IsSavedTestsActive));
        OnPropertyChanged(nameof(IsTestPacksActive));
        OnPropertyChanged(nameof(IsMacrosActive));
        OnPropertyChanged(nameof(IsSearchActive));
        OnPropertyChanged(nameof(IsElementCatalogActive));
        OnPropertyChanged(nameof(IsCorrectionActive));
        OnPropertyChanged(nameof(IsElementGroupsActive));
        OnPropertyChanged(nameof(IsHistoryActive));
        OnPropertyChanged(nameof(IsScheduledTasksActive));
        OnPropertyChanged(nameof(IsSettingsActive));
        OnPropertyChanged(nameof(IsHelpActive));

        // Az "Ütemezett feladatok" nézet Singleton ViewModel-je csak a program indulásakor
        // épül fel egyszer — ha közben a Web/Desktop/Mobil nézeten új ütemezés jön létre,
        // azt csak egy explicit újratöltés láttatja. Ahelyett hogy a felhasználónak minden
        // alkalommal kézzel kellene a "Frissítés" gombra kattintania, a nézet minden
        // odalátogatáskor automatikusan frissül — a gomb így csak kényelmi kiegészítés
        // marad azoknak, akik az oldalon időznek, és onnan szeretnék frissíteni.
        if (viewModel is ScheduledTasksViewModel scheduledTasksViewModel)
            scheduledTasksViewModel.LoadRowsCommand.Execute(null);

        // Az Áttekintés (kezdőlap) minden megnyitáskor újraszámolja az összesítést.
        if (viewModel is DashboardViewModel dashboardViewModel)
            dashboardViewModel.LoadCommand.Execute(null);

        // A Mentett tesztek nézet is minden odalátogatáskor újraolvassa a mappát — így a
        // frissen mentett tesztek azonnal megjelennek, külön frissítés nélkül.
        if (viewModel is SavedTestsViewModel savedTestsViewModel)
            savedTestsViewModel.LoadItemsCommand.Execute(null);

        // A Tesztcsomagok nézet is minden odalátogatáskor újratölti a csomagokat és a mentett teszteket.
        if (viewModel is TestPacksViewModel testPacksViewModel && !testPacksViewModel.IsEditing)
            testPacksViewModel.LoadCommand.Execute(null);

        // A Makrók nézet is minden odalátogatáskor újraolvassa a mappát és a mentett teszteket.
        if (viewModel is MacrosViewModel macrosViewModel)
            macrosViewModel.LoadCommand.Execute(null);

        // Az Elemtár nézet is minden odalátogatáskor újraolvassa a fájlt és a hivatkozásokat.
        if (viewModel is ElementCatalogViewModel elementCatalogViewModel)
            elementCatalogViewModel.LoadCommand.Execute(null);

        // A Mobil nézetre navigáláskor (akár telepítettük most az SDK-t, akár korábban
        // már megvolt, akár a felhasználó "Nem"-et választott) frissítjük az SDK-állapot
        // jelzést — enélkül a nézet a betöltéskori (esetleg elavult) állapotot mutatná.
        if (viewModel is MobileTestViewModel mobileTestViewModel)
            mobileTestViewModel.RefreshAndroidSdkStatusCommand.Execute(null);
    }
}
