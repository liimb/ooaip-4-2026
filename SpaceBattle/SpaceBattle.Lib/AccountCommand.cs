using App;

namespace SpaceBattle.Lib;

public class AccountCommand(AccountService accounts, AccountOperation operation, AccountRequest request,
    string sessionToken = "", CancellationToken token = default) : ICommand
{
    private Task<object?>? _result;
    public Task<object?> Result => _result ?? throw new InvalidOperationException("Command has not been executed.");
    public void Execute() => _result = accounts.ExecuteAsync(operation, request, sessionToken, token);
}
