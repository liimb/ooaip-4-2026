using System.Net.Http.Headers;
using SpaceBattle.Lib;

namespace SpaceBattle.Tests;

public class AccountTestClient
{
    public static async Task<AccountLogin> AuthorizeAsync(HttpClient client, AccountOptions options, Guid? id = null, AccountRole role = AccountRole.Administrator)
    {
        var store = new SnapshotStore(options.StoragePath);
        var email = Guid.NewGuid() + "@example.org";
        var user = new UserAccount(id ?? Guid.NewGuid(), email.ToUpperInvariant(), await new AccountSecrets().HashPasswordAsync(AccountTests.Fixture.Password), role, DateTimeOffset.UtcNow);
        await using (var lease = await store.LockAsync(default))
        {
            var archive = await store.ReadDocumentAsync<AccountArchive>(default) ?? new AccountArchive(1, [], [], [], []);
            await store.WriteDocumentAsync(archive with { Users = archive.Users.Append(user).ToArray() }, default);
        }
        var service = new AccountService(options, new AccountTests.Mail());
        var login = (AccountLogin)(await service.ExecuteAsync(AccountOperation.Login, new(email, AccountTests.Fixture.Password)))!;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", login.Token);
        return login;
    }
}
