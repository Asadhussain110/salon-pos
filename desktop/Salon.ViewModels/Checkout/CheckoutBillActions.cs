using System.Windows.Input;

namespace Salon.ViewModels;

public sealed partial class CheckoutScreenViewModel
{
    public bool ShowThermal => Writable && IsSaved && _hardware.Thermal();
    public bool ShowPrint => Writable && IsSaved && _hardware.WindowsPrinter();
    public bool ShowShare => Writable && IsSaved;
    public bool ShowDrawer => Writable && IsSaved && _actor.Role is ("owner" or "manager") && _hardware.Drawer?.Available == true;
    public ICommand Print => PrintBill(false);
    public ICommand PrintThermal => PrintBill(true);
    public ICommand WhatsApp => Share(BillShareChannel.WhatsApp);
    public ICommand EmailBill => Share(BillShareChannel.Email);
    public ICommand Drawer => Command(() => Perform(() =>
    {
        if (ShowDrawer && _hardware.Drawer?.OpenManually(_actor.StaffId) != true)
            throw new CheckoutSaveException("Drawer could not be opened.");
    }));

    private ICommand PrintBill(bool thermal) => Command(() => Perform(() =>
    {
        if (_saved is { } bill && (thermal ? ShowThermal : ShowPrint)) _hardware.Print(bill.BillId, _actor.StaffId, thermal);
    }));
    private ICommand Share(BillShareChannel channel) => Command(() => Perform(() =>
    {
        if (ShowShare && _saved is { } bill) _hardware.Share(bill.BillId, _actor.StaffId, channel);
    }));
}
