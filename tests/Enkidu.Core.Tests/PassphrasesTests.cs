namespace Enkidu.Core.Tests;

public sealed class PassphrasesTests
{
    private const string Right = "correct horse battery";

    private readonly WebStoreTests.Clock _clock = new();
    private readonly Passphrases _passphrases;
    private readonly Guid _laptop = Guid.CreateVersion7();

    public PassphrasesTests() => _passphrases = new Passphrases(_clock);

    [Fact]
    public void Only_the_passphrase_matches_its_hash_which_is_different_each_time()
    {
        var (hash, again) = (Passphrases.Hash(Right), Passphrases.Hash(Right));

        Assert.NotEqual(hash, again);
        Assert.DoesNotContain(Right, hash);
        Assert.Equal(
            (true, true, false, false),
            (_passphrases.Check(_laptop, hash, Right), _passphrases.Check(_laptop, again, Right),
                _passphrases.Check(_laptop, hash, Right + " "), _passphrases.Check(_laptop, hash, null)));
    }

    [Fact]
    public void After_five_wrong_ones_a_device_waits_even_with_the_right_one_and_no_other_device_does()
    {
        var hash = Passphrases.Hash(Right);
        var wrong = Enumerable.Range(0, 5).Select(_ => _passphrases.Check(_laptop, hash, "not it at all")).ToList();

        var locked = _passphrases.Check(_laptop, hash, Right);
        var other = _passphrases.Check(Guid.CreateVersion7(), hash, Right);
        _clock.Now += TimeSpan.FromMinutes(15);
        var later = _passphrases.Check(_laptop, hash, Right);

        Assert.Equal([false, false, false, false, false], wrong);
        Assert.Null(locked);
        Assert.Equal((true, true), (other, later));
    }

    [Fact]
    public void The_right_one_clears_the_count_of_wrong_ones()
    {
        var hash = Passphrases.Hash(Right);
        void Miss() => Assert.False(_passphrases.Check(_laptop, hash, "not it at all"));
        for (var i = 0; i < 4; i++)
        {
            Miss();
        }

        Assert.True(_passphrases.Check(_laptop, hash, Right));
        Miss();
        Miss();

        Assert.True(_passphrases.Check(_laptop, hash, Right));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("elevenchars", false)]
    [InlineData("twelve chars", true)]
    [InlineData("            ", false)]
    public void A_passphrase_has_twelve_characters_and_more_than_spaces(string? passphrase, bool taken)
    {
        Assert.Equal(taken, Passphrases.Problem(passphrase) is null);
        Assert.NotNull(Passphrases.Problem(new string('a', 201)));
    }
}
