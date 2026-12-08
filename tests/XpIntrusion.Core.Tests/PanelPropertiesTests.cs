using System.Security.Cryptography;
using XpIntrusion.Core.Feed;
using XpIntrusion.Core.Model;
using XpIntrusion.Core.Security;
using XpIntrusion.Drivers.Bosch;

namespace XpIntrusion.Core.Tests;

/// <summary>How a panel's saved settings become something the Event Server can watch.</summary>
public class PanelPropertiesTests
{
    private static readonly Guid Id = Guid.Parse("0f6d1f6e-52f5-4f0b-9a0f-3a4de2f8b1c7");

    private static Dictionary<string, string> Settings(string? address = "10.0.0.5", string? port = "7700", string? passcode = "enc:secret-code")
    {
        var p = new Dictionary<string, string>();
        if (address != null) p[BoschPanelProperties.Address] = address;
        if (port != null) p[BoschPanelProperties.Port] = port;
        if (passcode != null) p[BoschPanelProperties.Passcode] = passcode;
        return p;
    }

    /// <summary>Stands in for the Event Server's key: "enc:x" decrypts to "x", anything else was made for another server.</summary>
    private static string Decrypt(string stored) => stored.StartsWith("enc:") ? stored.Substring(4) : throw new CryptographicException("Wrong key.");

    [Fact]
    public void Complete_settings_give_a_panel_that_can_be_connected_to()
    {
        BoschPanelSettings? used = null;
        string? usedPasscode = null;

        PanelSource source = BoschPanelProperties.Read(Id, "Headquarters", Settings(port: "7701"), Decrypt, (s, code) =>
        {
            used = s;
            usedPasscode = code;
            return new DemoSiteFeed();
        });
        using ISiteFeed feed = source.Create();

        Assert.Equal((Id, "Headquarters", string.Empty), (source.Id, source.Name, source.Problem));
        Assert.Equal((Id, "Headquarters", "10.0.0.5", 7701), (used!.Id, used.Name, used.Host, used.Port));
        Assert.Equal("secret-code", usedPasscode);
    }

    [Theory]
    [InlineData(null, "7700", "enc:secret-code", "Enter the panel's address in the Management Client.")]
    [InlineData("  ", "7700", "enc:secret-code", "Enter the panel's address in the Management Client.")]
    [InlineData("10.0.0.5", "7700", null, "Enter the panel's automation passcode in the Management Client.")]
    [InlineData("10.0.0.5", "7700", "other-server-text", "The saved passcode was encrypted for a different Event Server. Enter it again in the Management Client.")]
    [InlineData("10.0.0.5", "7700", "enc:short", "The automation passcode must be 6 to 24 characters. Enter it again in the Management Client.")]
    [InlineData("10.0.0.5", "seven", "enc:secret-code", "The port must be a number from 1 to 65535. Correct it in the Management Client.")]
    [InlineData("10.0.0.5", "70000", "enc:secret-code", "The port must be a number from 1 to 65535. Correct it in the Management Client.")]
    public void Settings_that_cannot_work_say_what_to_do(string? address, string? port, string? passcode, string expected)
    {
        PanelSource source = BoschPanelProperties.Read(Id, "Annex", Settings(address, port, passcode), Decrypt);

        Assert.Equal(expected, source.Problem);
    }

    [Fact]
    public void A_panel_with_a_problem_is_listed_offline_and_is_never_connected_to()
    {
        bool made = false;
        PanelSource source = BoschPanelProperties.Read(Id, "Annex", Settings(passcode: null), Decrypt, (s, code) =>
        {
            made = true;
            return new DemoSiteFeed();
        });
        using var hub = new PanelHub();

        hub.Configure(new[] { source });

        PanelState panel = hub.Current.Panels.Single();
        Assert.Equal(("Annex", ConnectionState.Offline, "Enter the panel's automation passcode in the Management Client."), (panel.Name, panel.Connection, panel.Problem));
        Assert.False(made);
    }

    [Fact]
    public void A_missing_port_means_the_usual_one_and_a_missing_name_shows_the_address()
    {
        BoschPanelSettings? used = null;

        PanelSource source = BoschPanelProperties.Read(Id, " ", Settings(port: null), Decrypt, (s, code) =>
        {
            used = s;
            return new DemoSiteFeed();
        });
        using ISiteFeed feed = source.Create();

        Assert.Equal("10.0.0.5", source.Name);
        Assert.Equal(7700, used!.Port);
    }

    [Fact]
    public void Only_changes_to_how_the_panel_is_reached_change_the_connection_key()
    {
        string Key(string name, Dictionary<string, string> p) => BoschPanelProperties.Read(Id, name, p, Decrypt).ConnectionKey;
        string original = Key("Headquarters", Settings());

        Assert.Equal(original, Key("Head Office", Settings()));
        Assert.NotEqual(original, Key("Headquarters", Settings(address: "10.0.0.6")));
        Assert.NotEqual(original, Key("Headquarters", Settings(port: "7701")));
        Assert.NotEqual(original, Key("Headquarters", Settings(passcode: "enc:another-code")));
    }

    [Fact]
    public void The_connection_key_never_contains_the_passcode()
    {
        PanelSource source = BoschPanelProperties.Read(Id, "Headquarters", Settings(), Decrypt);

        Assert.DoesNotContain("secret-code", source.ConnectionKey);
    }

    [Fact]
    public void A_new_panel_starts_on_the_usual_port()
    {
        var p = new Dictionary<string, string>();

        BoschPanelProperties.ApplyDefaults(p);

        Assert.Equal("7700", p[BoschPanelProperties.Port]);
    }

    [Fact]
    public void A_passcode_encrypted_for_the_server_is_only_readable_with_its_key()
    {
        RSAParameters server = SecretBox.CreateKey();
        RSAParameters another = SecretBox.CreateKey();
        string publicKey = SecretBox.PublicKeyJson(server);

        string stored = SecretBox.Encrypt("secret-code", publicKey);

        Assert.True(SecretBox.IsEncrypted(stored));
        Assert.DoesNotContain("secret-code", stored);
        Assert.Equal("secret-code", SecretBox.Decrypt(stored, server));
        Assert.Throws<CryptographicException>(() => SecretBox.Decrypt(stored, another));

        PanelSource wrongServer = BoschPanelProperties.Read(Id, "Annex", Settings(passcode: stored), s => SecretBox.Decrypt(s, another));
        Assert.Equal("The saved passcode was encrypted for a different Event Server. Enter it again in the Management Client.", wrongServer.Problem);
    }
}
