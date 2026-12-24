using System.Collections;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using AT.Infrastructure;

namespace AT.App.Views;

/// <summary>
/// Kategória-választó: egy mező, ami a kiválasztott kategória teljes útvonalát mutatja ("Általános › REG1"),
/// kattintásra pedig behúzott fát nyit kereséssel. Használat:
/// &lt;views:CategoryPicker Categories="{Binding AvailableCategories}" SelectedId="{Binding SelectedCategoryId, Mode=TwoWay}" /&gt;
/// </summary>
public partial class CategoryPicker : UserControl, INotifyPropertyChanged
{
    public static readonly DependencyProperty CategoriesProperty = DependencyProperty.Register(
        nameof(Categories), typeof(IEnumerable), typeof(CategoryPicker),
        new PropertyMetadata(null, (d, e) => ((CategoryPicker)d).OnCategoriesChanged((IEnumerable?)e.OldValue, (IEnumerable?)e.NewValue)));

    public static readonly DependencyProperty SelectedIdProperty = DependencyProperty.Register(
        nameof(SelectedId), typeof(string), typeof(CategoryPicker),
        new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
            (d, _) => ((CategoryPicker)d).OnSelectedIdChanged()));

    private ICollectionView? _view;
    private bool _syncing;
    private string _searchText = "";

    public CategoryPicker()
    {
        InitializeComponent();
    }

    public IEnumerable? Categories
    {
        get => (IEnumerable?)GetValue(CategoriesProperty);
        set => SetValue(CategoriesProperty, value);
    }

    public string SelectedId
    {
        get => (string?)GetValue(SelectedIdProperty) ?? "";
        set => SetValue(SelectedIdProperty, value);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string DisplayText
    {
        get
        {
            if (Categories is null || string.IsNullOrEmpty(SelectedId))
                return "Válassz kategóriát";

            var found = Categories.OfType<TestCategory>().FirstOrDefault(c => c.Id == SelectedId);
            return found is null ? "Válassz kategóriát" : (string.IsNullOrEmpty(found.DisplayName) ? found.Name : found.DisplayName);
        }
    }

    public string SearchText
    {
        get => _searchText;
        set
        {
            _searchText = value ?? "";
            Raise(nameof(SearchText));
            Raise(nameof(IsSearching));
            _view?.Refresh();
            Raise(nameof(NoResults));
        }
    }

    public bool IsSearching => !string.IsNullOrWhiteSpace(_searchText);

    public bool NoResults => _view is not null && _view.IsEmpty;

    private void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    private void OnCategoriesChanged(IEnumerable? oldValue, IEnumerable? newValue)
    {
        if (oldValue is INotifyCollectionChanged oldNotify)
            oldNotify.CollectionChanged -= OnCollectionChanged;
        if (newValue is INotifyCollectionChanged newNotify)
            newNotify.CollectionChanged += OnCollectionChanged;

        if (newValue is null)
        {
            _view = null;
            List.ItemsSource = null;
        }
        else
        {
            _view = new CollectionViewSource { Source = newValue }.View;
            _view.Filter = FilterItem;
            List.ItemsSource = _view;
        }

        SyncListSelection();
        Raise(nameof(DisplayText));
    }

    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        // A lista újratöltésekor (Clear + Add) a kiválasztott elem neve vagy helye változhat.
        Dispatcher.BeginInvoke(new Action(() =>
        {
            SyncListSelection();
            Raise(nameof(DisplayText));
            Raise(nameof(NoResults));
        }));
    }

    private void OnSelectedIdChanged()
    {
        SyncListSelection();
        Raise(nameof(DisplayText));
    }

    private bool FilterItem(object item)
    {
        if (!IsSearching || item is not TestCategory category)
            return true;

        var haystack = string.IsNullOrEmpty(category.DisplayName) ? category.Name : category.DisplayName;
        return haystack.Contains(_searchText.Trim(), StringComparison.CurrentCultureIgnoreCase);
    }

    private void SyncListSelection()
    {
        _syncing = true;
        try
        {
            List.SelectedValue = string.IsNullOrEmpty(SelectedId) ? null : SelectedId;
        }
        finally
        {
            _syncing = false;
        }
    }

    private void List_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || List.SelectedValue is not string id)
            return;

        SelectedId = id;
        DropPopup.IsOpen = false;
    }

    private void DropPopup_Opened(object? sender, EventArgs e)
    {
        SearchText = "";
        SyncListSelection();
        if (List.SelectedItem is not null)
            List.ScrollIntoView(List.SelectedItem);
        SearchBox.Focus();
    }

    private void DropPopup_Closed(object? sender, EventArgs e)
    {
        SearchText = "";
    }
}
