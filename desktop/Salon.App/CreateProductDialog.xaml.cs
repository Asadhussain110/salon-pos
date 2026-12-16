using System.Windows;
using Salon.ViewModels;

namespace Salon.App;

public partial class CreateProductDialog : Window
{
    private readonly Func<CreateProductViewModel, bool> _save;

    public CreateProductDialog(CreateProductViewModel model, Func<CreateProductViewModel, bool> save)
    {
        InitializeComponent();
        DataContext = model;
        _save = save;
    }

    private void Save(object sender, RoutedEventArgs e)
    {
        if (_save((CreateProductViewModel)DataContext)) DialogResult = true;
    }
}
