using Shirabe.Client.Services;

using Xunit;

namespace Shirabe.Tests;

/// <summary>Against the real login keychain, under a random name that is removed again.</summary>
public sealed class MacSecretStoreTests
{
    [Fact]
    public void A_secret_is_saved_replaced_and_removed()
    {
        if (!OperatingSystem.IsMacOS())
        {
            Assert.Skip("Needs macOS.");
            return;
        }

        var store = new MacSecretStore();
        var name = $"test-{Guid.NewGuid():N}";
        try
        {
            Assert.Null(store.Read(name));

            store.Write(name, """{"key":"пароль 🔑"}""");
            Assert.Equal("""{"key":"пароль 🔑"}""", new MacSecretStore().Read(name));

            store.Write(name, "second");
            Assert.Equal("second", store.Read(name));

            store.Delete(name);
            Assert.Null(store.Read(name));
            store.Delete(name); // nothing to remove is fine
        }
        finally
        {
            store.Delete(name);
        }
    }
}