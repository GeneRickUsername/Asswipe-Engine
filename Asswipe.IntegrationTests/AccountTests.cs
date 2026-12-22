using Asswipe.Shared.Network.Accounts;
using Xunit;

namespace Asswipe.IntegrationTests;

public sealed class AccountTests
{
    [Fact]
    public void LoginsArriveSealedAndAccountsKeepTheirPasswordAndAdminRights()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var key = ServerKey.LoadOrCreate(Path.Combine(folder.FullName, "server.key"));
            using var exchange = LoginChannel.NewExchange();
            var hello = LoginChannel.Hello(key, exchange);
            var typed = new Credentials("Cheese", "correct horse");
            var sent = LoginChannel.Seal(hello, typed).Value;
            Assert.Equal(typed, LoginChannel.Open(exchange, sent));
            using var otherConnection = LoginChannel.NewExchange();
            Assert.Null(LoginChannel.Open(otherConnection, sent));

            var known = new KnownServers(Path.Combine(folder.FullName, "known.json"));
            Assert.True(known.Trust("host:7777", hello.IdentityKey));
            Assert.False(known.Trust("host:7777", ServerKey.LoadOrCreate(Path.Combine(folder.FullName, "impostor.key")).PublicKey));

            string accounts = Path.Combine(folder.FullName, "accounts.json");
            var store = new AccountStore(accounts);
            var mine = store.Register("Cheese", PasswordHash.Create("correct horse"), "1.2.3.4", DateTime.UtcNow);
            Assert.Null(store.Register("cheese", "", "1.2.3.4", DateTime.UtcNow));
            store.SetAdmin(mine, true);

            var reloaded = new AccountStore(accounts).Find("CHEESE");
            Assert.True(reloaded.Admin);
            Assert.True(PasswordHash.Verify("correct horse", reloaded.PasswordHash));
            Assert.False(PasswordHash.Verify("wrong horse", reloaded.PasswordHash));

            store.SetBan(mine, true, "cheating");
            var other = store.Register("Milk", "", "5.6.7.8", DateTime.UtcNow);
            Assert.Equal(mine, store.BanAgainst(mine, "9.9.9.9"));
            Assert.Equal(mine, store.BanAgainst(null, "1.2.3.4"));
            Assert.Null(store.BanAgainst(null, "9.9.9.9"));
            Assert.Null(store.BanAgainst(other, "1.2.3.4"));
            store.SetBan(mine, false);
            Assert.Null(store.BanAgainst(mine, "1.2.3.4"));
            Assert.DoesNotContain("correct horse", File.ReadAllText(accounts));
        }
        finally { folder.Delete(recursive: true); }
    }
}
