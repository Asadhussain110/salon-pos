using System.Windows.Controls;

namespace Salon.App;

public partial class MoneyView : UserControl
{
    public MoneyView()
    {
        InitializeComponent();
        IsVisibleChanged += (_, _) => SelectInitialPage();
        DataContextChanged += (_, _) => SelectInitialPage();
    }

    private void SelectInitialPage()
    {
        if (IsVisible && DataContext is Salon.ViewModels.MoneyScreenViewModel model)
            model.Activate();
    }
}
