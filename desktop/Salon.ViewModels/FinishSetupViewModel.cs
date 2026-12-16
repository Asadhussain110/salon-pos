using Salon.Services.Setup;
namespace Salon.ViewModels;
/// <summary>
/// D13/UXX-03: platform-neutral finish-setup state. The service re-checks role, branch,
/// main-till and prefix rules at commit; the suggested prefix is only a preview.
/// </summary>
public sealed class FinishSetupViewModel(IFinishSetupService service)
{
    public ViewStatus Status { get; private set; } = ViewStatus.Loading; public IReadOnlyList<BranchOption> Branches { get; private set; } = [];
    public Guid? BranchId { get; private set; } public string DeviceName { get; set; } = "";
    public bool IsMainTill { get; set; } public string? SuggestedPrefix { get; private set; }
    public string? ErrorMessage { get; private set; }
    public bool CanSubmit => (Status is ViewStatus.Content or ViewStatus.Error) && SuggestedPrefix is not null && BranchId is not null && !string.IsNullOrWhiteSpace(DeviceName);
    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        Status = ViewStatus.Loading; ErrorMessage = null;
        try
        {
            Branches = await service.LoadBranchesAsync(cancellationToken);
            BranchId = Branches.Count > 0 ? Branches[0].Id : null;
            SuggestedPrefix = BranchId is { } branchId ? await service.SuggestPrefixAsync(branchId, cancellationToken) : null;
            Status = Branches.Count == 0 ? ViewStatus.Empty : ViewStatus.Content;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception error) { Fail(error); }
    }
    public async Task SelectBranchAsync(Guid branchId, CancellationToken cancellationToken = default)
    {
        BranchId = branchId;
        SuggestedPrefix = null;
        ErrorMessage = null;
        try
        {
            SuggestedPrefix = await service.SuggestPrefixAsync(branchId, cancellationToken);
            Status = ViewStatus.Content;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception error) { Fail(error); }
    }
    public async Task<bool> SubmitAsync(CancellationToken cancellationToken = default)
    {
        if (!CanSubmit) return false;
        Status = ViewStatus.Loading; ErrorMessage = null;
        try
        {
            await service.CompleteAsync(BranchId!.Value, DeviceName, IsMainTill, cancellationToken);
            Status = ViewStatus.Completed;
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception error) { Fail(error); return false; }
    }
    public void MarkOffline() => Status = ViewStatus.Offline;
    private void Fail(Exception error)
    {
        Status = ViewStatus.Error;
        ErrorMessage = error is FinishSetupException ? error.Message : "Finish setup is unavailable. Try again.";
    }
}