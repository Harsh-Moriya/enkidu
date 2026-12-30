namespace Enkidu.Core.Tests;

public sealed class WebStoreTests : IDisposable
{
    private readonly TemporaryStore _store = new();
    private readonly Clock _clock = new();
    private readonly WebStore _web;

    public WebStoreTests() => _web = new WebStore(_store.Database, _clock);

    public void Dispose() => _store.Dispose();

    private WebPasskey Passkey(byte id = 1) =>
        new([id, 2, 3], [4, 5], 0, ["internal"], true, false, false, [6], [7], _clock.Now);

    [Fact]
    public void A_passkey_is_read_back_as_it_was_kept_with_what_a_sign_in_changes()
    {
        var device = _web.Add("phone", Passkey());

        _web.SignedIn([1, 2, 3], 4_000_000_000, backedUp: true);
        var read = _web.FindPasskey([1, 2, 3])!;

        Assert.Equal((4_000_000_000u, true, true, false), (read.SignCount, read.IsBackedUp, read.IsUserVerified, read.IsBackupEligible));
        Assert.Equal([4, 5], read.PublicKey);
        Assert.Equal(["internal"], read.Transports!);
        Assert.Equal(device.Id, _web.DeviceOf([1, 2, 3])!.Id);
        Assert.Null(_web.FindPasskey([9]));
    }

    [Fact]
    public void Only_a_device_that_is_still_signed_in_is_sent_to_and_each_address_once()
    {
        var phone = _web.Add("phone", Passkey(1));
        var tablet = _web.Add("tablet", Passkey(2));
        var again = _web.Add("phone again", Passkey(3));
        var sessions = new[] { _web.StartSession(phone.Id), _web.StartSession(tablet.Id), _web.StartSession(again.Id) };
        _web.Subscribe(phone.Id, "https://push.example/one", "key", "auth", details: true);
        var added = _clock.Now;
        _clock.Now += TimeSpan.FromDays(1);
        _web.Subscribe(phone.Id, "https://push.example/two", "key2", "auth2", details: false);
        _web.Subscribe(tablet.Id, "https://push.example/tablet", "key", "auth", details: true);

        var changed = _web.SubscriptionOf(phone.Id);
        _web.Gone(phone.Id, "https://push.example/one");
        var stillThere = _web.SubscriptionOf(phone.Id);
        _web.Subscribe(again.Id, "https://push.example/two", "key3", "auth3", details: true);
        var moved = _web.Subscribers().Select(subscription => subscription.DeviceId).Order();
        _web.EndSession(sessions[1]);
        var afterSignOut = _web.SubscriptionOf(tablet.Id);
        _clock.Now += WebStore.SessionLife;
        var afterThirtyDays = _web.Subscribers();
        _web.Gone(again.Id, "https://push.example/two");

        Assert.Equal(new WebSubscription(phone.Id, "https://push.example/two", "key2", "auth2", false, added), changed);
        Assert.Equal(changed, stillThere);
        Assert.Equal(new[] { tablet.Id, again.Id }.Order(), moved);
        Assert.Null(afterSignOut);
        Assert.Empty(afterThirtyDays);
        Assert.Null(_web.SubscriptionOf(again.Id));
    }

    [Fact]
    public void Removing_a_device_takes_its_subscription_with_it()
    {
        var phone = _web.Add("phone", Passkey());
        _web.Subscribe(phone.Id, "https://push.example/one", "key", "auth", details: true);

        _web.Remove("phone");

        Assert.Null(_web.SubscriptionOf(phone.Id));
    }

    [Fact]
    public void A_computer_with_a_passphrase_is_a_device_found_only_by_the_key_its_browser_keeps()
    {
        var phone = _web.Add("phone", Passkey());
        var (laptop, key) = _web.AddWithPassphrase("Phone", "the-hash");

        var found = _web.DeviceWithKey(key);
        var session = _web.StartSession(laptop.Id);

        Assert.Equal("Phone 2", laptop.Name);
        Assert.Equal(new WebPassphraseDevice(laptop.Id, "Phone 2", "the-hash"), found);
        Assert.Null(_web.DeviceWithKey(key + "x"));
        Assert.Equal((null, "the-hash"), (_web.PassphraseOf(phone.Id), _web.PassphraseOf(laptop.Id)));
        // It has no passkey, so nothing that works with passkeys takes it for one.
        Assert.Equal([1, 2, 3], Assert.Single(_web.Passkeys()).CredentialId);
        Assert.Null(_web.PasskeyOf(laptop.Id));
        Assert.Equal(["phone", "Phone 2"], _web.Devices().Select(device => device.Name));
        Assert.Equal(laptop.Id, _web.UseSession(session)!.DeviceId);

        _web.Remove("Phone 2");

        Assert.Null(_web.DeviceWithKey(key));
        Assert.Null(_web.UseSession(session));
    }

    [Fact]
    public void A_name_that_is_taken_gets_a_number()
    {
        var names = new[] { _web.Add("phone", Passkey(1)), _web.Add("Phone", Passkey(2)), _web.Add("phone", Passkey(3)) };

        Assert.Equal(["phone", "Phone 2", "phone 3"], names.Select(device => device.Name));
    }

    [Fact]
    public void A_session_lasts_thirty_days_from_its_last_use_and_the_database_does_not_hold_its_value()
    {
        var device = _web.Add("phone", Passkey());
        var token = _web.StartSession(device.Id);

        var soon = _web.UseSession(token);
        _clock.Now += TimeSpan.FromDays(29);
        var later = _web.UseSession(token);
        _clock.Now += TimeSpan.FromDays(29);
        var again = _web.UseSession(token);
        _clock.Now += WebStore.SessionLife;
        var ended = _web.UseSession(token);

        Assert.Equal(new WebSession(device.Id, Extended: false), soon);
        Assert.Equal(new WebSession(device.Id, Extended: true), later);
        Assert.NotNull(again);
        Assert.Null(ended);
        using var connection = _store.Database.Open();
        Assert.DoesNotContain(token, Dapper.SqlMapper.ExecuteScalar<string>(connection, "SELECT hex(token_hash) FROM web_sessions"));
    }

    [Fact]
    public void Signing_out_ends_one_session_and_removing_a_device_ends_all_of_its_own()
    {
        var phone = _web.Add("phone", Passkey(1));
        var tablet = _web.Add("tablet", Passkey(2));
        var (first, second, other) = (_web.StartSession(phone.Id), _web.StartSession(phone.Id), _web.StartSession(tablet.Id));

        _web.EndSession(first);
        var afterSignOut = (_web.UseSession(first), _web.UseSession(second)?.DeviceId);
        var removed = _web.Remove("PHONE");

        Assert.Equal((null, phone.Id), afterSignOut);
        Assert.Equal(phone.Id, removed!.Id);
        Assert.Null(_web.UseSession(second));
        Assert.NotNull(_web.UseSession(other));
        Assert.Equal(["tablet"], _web.Devices().Select(device => device.Name));
        Assert.Null(_web.Remove("phone"));
        Assert.Equal("tablet", _web.Remove(tablet.Id.ToString())!.Name);
    }

    [Fact]
    public void A_pairing_code_works_once_however_it_is_typed()
    {
        var codes = new PairingCodes(_clock);
        var (code, expires) = codes.Make();
        var typed = code.Replace("-", " ").ToLowerInvariant();

        Assert.Matches("^[A-HJ-NP-Z2-9]{4}-[A-HJ-NP-Z2-9]{4}$", code);
        Assert.Equal(_clock.Now + PairingCodes.Life, expires);
        Assert.True(codes.IsValid(typed));
        Assert.True(codes.Take(typed));
        Assert.False(codes.Take(code));
    }

    [Fact]
    public void A_pairing_code_ends_after_ten_minutes_or_five_wrong_guesses()
    {
        var codes = new PairingCodes(_clock);
        var (late, _) = codes.Make();
        _clock.Now += PairingCodes.Life;
        var expired = codes.IsValid(late);

        var (guessed, _) = codes.Make();
        for (var guess = 0; guess < 4; guess++)
        {
            Assert.False(codes.IsValid("AAAA-AAAA"));
        }

        var afterFour = codes.IsValid(guessed);
        Assert.False(codes.IsValid(null));

        Assert.Equal((false, true, false), (expired, afterFour, codes.IsValid(guessed)));
    }

    internal sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
