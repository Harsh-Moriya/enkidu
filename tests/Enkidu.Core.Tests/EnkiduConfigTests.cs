using Enkidu.Core.Tools;

namespace Enkidu.Core.Tests;

public sealed class EnkiduConfigTests : IDisposable
{
    private readonly TemporaryHome _home = new();

    public void Dispose() => _home.Dispose();

    [Fact]
    public void Missing_file_and_untouched_template_give_the_default_port()
    {
        Assert.Equal(EnkiduConfig.DefaultServicePort, EnkiduConfig.Load(_home.Paths).ServicePort);

        HomeBootstrap.Run(_home.Paths);

        Assert.Equal(EnkiduConfig.DefaultServicePort, EnkiduConfig.Load(_home.Paths).ServicePort);
    }

    [Fact]
    public void Uncommenting_the_template_and_changing_the_port_takes_effect()
    {
        HomeBootstrap.Run(_home.Paths);
        var edited = File.ReadAllText(_home.Paths.ConfigFile)
            .Replace("# service:", "service:")
            .Replace($"#   port: {EnkiduConfig.DefaultServicePort}", "  port: 5123");
        File.WriteAllText(_home.Paths.ConfigFile, edited);

        Assert.Equal(5123, EnkiduConfig.Load(_home.Paths).ServicePort);
    }

    [Fact]
    public void Models_default_to_built_in_ones_until_the_template_is_changed()
    {
        HomeBootstrap.Run(_home.Paths);
        var untouched = EnkiduConfig.Load(_home.Paths);
        var edited = File.ReadAllText(_home.Paths.ConfigFile)
            .Replace("# model:", "model:")
            .Replace($"#   default: {EnkiduConfig.BuiltInDefaultModel}", "  default: openrouter:vendor/name:free")
            .Replace($"#   cheap: {EnkiduConfig.BuiltInCheapModel}", "  cheap: other:small");
        File.WriteAllText(_home.Paths.ConfigFile, edited);

        var changed = EnkiduConfig.Load(_home.Paths);

        Assert.Equal(
            (EnkiduConfig.BuiltInDefaultModel, EnkiduConfig.BuiltInCheapModel), (untouched.DefaultModel, untouched.CheapModel));
        Assert.Equal(("openrouter:vendor/name:free", "other:small"), (changed.DefaultModel, changed.CheapModel));
    }

    [Fact]
    public void The_sandbox_is_auto_without_network_until_the_settings_say_otherwise()
    {
        HomeBootstrap.Run(_home.Paths);
        var untouched = EnkiduConfig.Load(_home.Paths).Sandbox!;
        var folder = OperatingSystem.IsWindows() ? @"C:\node\" : "/opt/node/";
        File.WriteAllText(
            _home.Paths.ConfigFile,
            $"sandbox:\n  mode: required\n  network: true\n  read_only: ['{folder}']\n  memory_mb: 512\n  processes: 64\n");

        var changed = EnkiduConfig.Load(_home.Paths).Sandbox!;

        Assert.Equal((SandboxMode.Auto, false, 2048, 512), (untouched.Mode, untouched.Network, untouched.MemoryMegabytes, untouched.Processes));
        Assert.Empty(untouched.ReadOnly ?? []);
        Assert.Equal((SandboxMode.Required, true, 512, 64), (changed.Mode, changed.Network, changed.MemoryMegabytes, changed.Processes));
        Assert.Equal([folder[..^1]], changed.ReadOnly!);
    }

    [Fact]
    public void A_sandbox_section_may_name_only_what_it_changes_and_the_limits_may_be_as_low_as_one()
    {
        HomeBootstrap.Run(_home.Paths);
        File.WriteAllText(_home.Paths.ConfigFile, "sandbox:\n  memory_mb: 1\n  processes: 1\n");

        var loaded = EnkiduConfig.Load(_home.Paths).Sandbox!;

        Assert.Equal((SandboxMode.Auto, 1, 1), (loaded.Mode, loaded.MemoryMegabytes, loaded.Processes));
        Assert.Empty(loaded.ReadOnly!);
    }

    [Fact]
    public void The_daily_limit_on_task_runs_is_off_until_the_settings_name_one()
    {
        HomeBootstrap.Run(_home.Paths);
        var untouched = EnkiduConfig.Load(_home.Paths).DailyCapUsd;
        File.WriteAllText(_home.Paths.ConfigFile, "caps:\n  daily_usd: 2.5\n");

        Assert.Equal((null, 2.5), (untouched, EnkiduConfig.Load(_home.Paths).DailyCapUsd));
    }

    [Fact]
    public void The_daily_limit_and_the_chat_folder_are_written_into_their_sections_and_the_rest_is_kept()
    {
        Directory.CreateDirectory(_home.Paths.Home);
        File.WriteAllText(_home.Paths.ConfigFile, "# mine\nservice:\n  port: 5000\ncaps:\n  # the limit\n  daily_usd: 1\n");
        // A path may hold what YAML would read as something else.
        var folder = Path.Combine(_home.Paths.Home, "it's: here #1");

        EnkiduConfig.SaveDailyCap(_home.Paths, 2.5);
        var set = EnkiduConfig.SaveChatFolder(_home.Paths, folder);
        var written = File.ReadAllText(_home.Paths.ConfigFile);
        EnkiduConfig.SaveDailyCap(_home.Paths, null);
        var cleared = EnkiduConfig.SaveChatFolder(_home.Paths, null);

        Assert.Equal((2.5, folder, 5000), (set.DailyCapUsd, set.ChatFolder, set.ServicePort));
        Assert.StartsWith("# mine\nservice:\n  port: 5000\ncaps:\n  # the limit\n  daily_usd: 2.5\n", written);
        Assert.Equal((null, null, 5000), (cleared.DailyCapUsd, cleared.ChatFolder, cleared.ServicePort));
    }

    [Fact]
    public void The_folder_of_chats_that_name_none_is_unset_until_the_settings_give_a_full_path_and_a_relative_one_is_refused()
    {
        HomeBootstrap.Run(_home.Paths);
        var untouched = EnkiduConfig.Load(_home.Paths).ChatFolder;
        var folder = Path.Combine(_home.Paths.Home, "work");
        File.WriteAllText(_home.Paths.ConfigFile, $"chats:\n  working_folder: \"{folder.Replace("\\", "\\\\")}\"\n");
        var given = EnkiduConfig.Load(_home.Paths).ChatFolder;
        File.WriteAllText(_home.Paths.ConfigFile, "chats:\n  working_folder: work\n");

        Assert.Equal((null, folder), (untouched, given));
        Assert.Contains("chats.working_folder", Assert.Throws<InvalidDataException>(() => EnkiduConfig.Load(_home.Paths)).Message);
    }

    // The YAML library's own words name the program's types, which tell nobody what to change.
    [Theory]
    [InlineData("foo: 1\n", "line 1: there is no setting `foo`.")]
    [InlineData("service:\n  porte: 1\n", "line 2: there is no setting `porte`.")]
    [InlineData("service: 5\n", "line 1: `service` must be `name: value` lines.")]
    [InlineData("service:\n  port: soon\n", "line 2: `service.port` must be a whole number.")]
    [InlineData("claude:\n  models: opus\n", "line 2: `claude.models` must be a list.")]
    [InlineData("claude:\n  models:\n    - a: b\n", "line 3: each item of `claude.models` must be text.")]
    [InlineData("model:\n  default: [a]\n", "line 2: `model.default` must be text.")]
    [InlineData("sandbox:\n  network: often\n", "line 2: `sandbox.network` must be true or false.")]
    [InlineData("caps:\n  daily_usd: lots\n", "line 2: `caps.daily_usd` must be a number.")]
    [InlineData("- a\n", "line 1: the file must be `name: value` lines.")]
    public void A_setting_of_the_wrong_kind_is_said_in_the_words_of_the_file(string yaml, string said)
    {
        Directory.CreateDirectory(_home.Paths.Home);
        File.WriteAllText(_home.Paths.ConfigFile, yaml);

        Assert.Equal(
            $"Cannot read {_home.Paths.ConfigFile}, {said}",
            Assert.Throws<InvalidDataException>(() => EnkiduConfig.Load(_home.Paths)).Message);
    }

    [Theory]
    [InlineData("caps:\n  daily_usd: 0\n")]
    [InlineData("caps:\n  daily_usd: -3\n")]
    public void A_daily_limit_that_is_not_more_than_nothing_is_refused(string yaml)
    {
        Directory.CreateDirectory(_home.Paths.Home);
        File.WriteAllText(_home.Paths.ConfigFile, yaml);

        Assert.Contains("caps.daily_usd", Assert.Throws<InvalidDataException>(() => EnkiduConfig.Load(_home.Paths)).Message);
    }

    [Theory]
    [InlineData("sandbox:\n  mode: strict\n", "sandbox.mode")]
    [InlineData("sandbox:\n  read_only: [node]\n", "sandbox.read_only")]
    [InlineData("sandbox:\n  memory_mb: 0\n", "sandbox.memory_mb")]
    [InlineData("sandbox:\n  processes: 0\n", "sandbox.processes")]
    public void A_sandbox_setting_that_cannot_be_used_is_refused(string yaml, string setting)
    {
        Directory.CreateDirectory(_home.Paths.Home);
        File.WriteAllText(_home.Paths.ConfigFile, yaml);

        var refused = Assert.Throws<InvalidDataException>(() => EnkiduConfig.Load(_home.Paths));

        Assert.Contains(setting, refused.Message);
    }

    [Theory]
    [InlineData("", true, false)]
    [InlineData("model:\n  default: openrouter:vendor/name", true, false)]
    [InlineData("model:\n  reasoning: off", true, true)]
    [InlineData("model:\n  reasoning: default", false, false)]
    public void Only_the_built_in_model_skips_reasoning_unless_the_settings_say(string yaml, bool builtIn, bool other)
    {
        Directory.CreateDirectory(_home.Paths.Home);
        File.WriteAllText(_home.Paths.ConfigFile, yaml);

        var config = EnkiduConfig.Load(_home.Paths);

        Assert.Equal(
            (builtIn, other),
            (config.SkipsReasoning(EnkiduConfig.BuiltInDefaultModel), config.SkipsReasoning("openrouter:vendor/name")));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(65535)]
    public void The_lowest_and_highest_ports_are_accepted(int port)
    {
        Directory.CreateDirectory(_home.Paths.Home);
        File.WriteAllText(_home.Paths.ConfigFile, $"service:\n  port: {port}");

        Assert.Equal(port, EnkiduConfig.Load(_home.Paths).ServicePort);
    }

    [Fact]
    public void The_claude_program_and_extra_models_come_from_the_file_and_default_to_none()
    {
        Directory.CreateDirectory(_home.Paths.Home);

        var none = EnkiduConfig.Load(_home.Paths);
        File.WriteAllText(_home.Paths.ConfigFile, "claude:\n  path: /opt/claude\n  models: [claude-fable-5-2, other]");
        var set = EnkiduConfig.Load(_home.Paths);

        Assert.Null(none.ClaudePath);
        Assert.Empty(none.ClaudeModels!);
        Assert.Equal("/opt/claude", set.ClaudePath);
        Assert.Equal(["claude-fable-5-2", "other"], set.ClaudeModels);
    }

    [Theory]
    [InlineData("service:\n  port: 0")]
    [InlineData("claude:\n  models: [\"two words\"]")]
    [InlineData("claude:\n  models: [\"\"]")]
    [InlineData("claude:\n  pat: /opt/claude")]
    [InlineData("service:\n  port: 65536")]
    [InlineData("service:\n  port: soon")]
    [InlineData("service:\n  prot: 5123")]
    [InlineData("service: [")]
    [InlineData("model:\n  default: vendor/name")]
    [InlineData("model:\n  default: \":name\"")]
    [InlineData("model:\n  cheap: \"openrouter:\"")]
    [InlineData("model:\n  reasoning: none")]
    public void Bad_settings_are_reported_with_the_file_name(string yaml)
    {
        Directory.CreateDirectory(_home.Paths.Home);
        File.WriteAllText(_home.Paths.ConfigFile, yaml);

        var exception = Assert.Throws<InvalidDataException>(() => EnkiduConfig.Load(_home.Paths));

        Assert.Contains(_home.Paths.ConfigFile, exception.Message);
    }

    [Fact]
    public void The_web_app_is_off_until_a_domain_is_set_and_setting_it_keeps_the_rest_of_the_file()
    {
        HomeBootstrap.Run(_home.Paths);
        const string Own = "# mine\nmodel:\n  reasoning: off\ntimezone: Europe/London\n";
        File.WriteAllText(_home.Paths.ConfigFile, Own);
        var untouched = EnkiduConfig.Load(_home.Paths).Web;

        EnkiduConfig.SaveWeb(_home.Paths, new WebSettings("app.example.com", 47319));
        EnkiduConfig.SaveWeb(_home.Paths, new WebSettings("chat.example.com", 5000));
        var set = EnkiduConfig.Load(_home.Paths).Web;
        var written = File.ReadAllText(_home.Paths.ConfigFile);
        EnkiduConfig.SaveWeb(_home.Paths, null);

        Assert.Null(untouched);
        Assert.Equal(new WebSettings("chat.example.com", 5000), set);
        Assert.Equal(Own + "web:\n  domain: chat.example.com\n  port: 5000\n", written);
        Assert.Equal(Own, File.ReadAllText(_home.Paths.ConfigFile));
    }

    [Theory]
    // No section yet, and no newline at the end.
    [InlineData("", "a:one", null, null, "model:\n  default: a:one\n")]
    [InlineData("timezone: UTC", null, "a:two", null, "timezone: UTC\nmodel:\n  cheap: a:two\n")]
    // A line that is there is changed where it is; a new one is indented as the rest are.
    [InlineData(
        "model:\n    cheap: a:old # mine\n# note\n    reasoning: off\nweb:\n  domain: localhost\n", "a:one", "a:two", null,
        "model:\n    default: a:one\n    cheap: a:two\n# note\n    reasoning: off\nweb:\n  domain: localhost\n")]
    // An empty one takes its line out, and only that one.
    [InlineData("model:\n  default: a:one\n  cheap: a:two\ntimezone: UTC\n", "", null, null, "model:\n  cheap: a:two\ntimezone: UTC\n")]
    [InlineData("model:", null, null, "off", "model:\n  reasoning: off\n")]
    [InlineData("# mine\n", "", "", "", "# mine\n")]
    // A line that holds only spaces does not end its section.
    [InlineData("model:\n  cheap: a:two\n  \n  default: a:old\n", "a:one", null, null, "model:\n  cheap: a:two\n  \n  default: a:one\n")]
    public void Model_settings_are_saved_line_by_line(
        string before, string? defaultModel, string? cheapModel, string? reasoning, string after)
    {
        HomeBootstrap.Run(_home.Paths);
        File.WriteAllText(_home.Paths.ConfigFile, before);

        var saved = EnkiduConfig.SaveModels(_home.Paths, defaultModel, cheapModel, reasoning);

        Assert.Equal(after, File.ReadAllText(_home.Paths.ConfigFile));
        Assert.Equal(EnkiduConfig.Load(_home.Paths).DefaultModel, saved.DefaultModel);
    }

    [Fact]
    public void A_model_section_that_cannot_take_a_line_is_left_as_it_was()
    {
        HomeBootstrap.Run(_home.Paths);
        const string Own = "model: {cheap: a:two}\n";
        File.WriteAllText(_home.Paths.ConfigFile, Own);

        Assert.Throws<InvalidDataException>(() => EnkiduConfig.SaveModels(_home.Paths, "a:one", null, null));

        Assert.Equal(Own, File.ReadAllText(_home.Paths.ConfigFile));
    }

    [Fact]
    public void Saved_model_settings_are_used_at_once()
    {
        HomeBootstrap.Run(_home.Paths);
        var live = new LiveModels(_home.Paths, EnkiduConfig.Load(_home.Paths));
        var usual = live.SkipsReasoning(EnkiduConfig.BuiltInDefaultModel);

        live.Save("a:one", null, "off");

        Assert.True(usual);
        Assert.Equal(("a:one", EnkiduConfig.BuiltInCheapModel, "off"), (live.Default, live.Cheap, live.Reasoning));
        Assert.True(live.SkipsReasoning("a:one"));
    }

    [Fact]
    public void A_web_section_written_by_hand_is_replaced_whole_and_no_port_means_the_usual_one()
    {
        Directory.CreateDirectory(_home.Paths.Home);
        File.WriteAllText(_home.Paths.ConfigFile, "web:\n  # where\n \t\n\n  domain: App.Example.com\ncaps:\n  daily_usd: 1\n");

        var read = EnkiduConfig.Load(_home.Paths).Web;
        EnkiduConfig.SaveWeb(_home.Paths, null);

        Assert.Equal(new WebSettings("app.example.com", WebSettings.DefaultPort), read);
        Assert.Equal("caps:\n  daily_usd: 1\n", File.ReadAllText(_home.Paths.ConfigFile));
    }

    [Theory]
    [InlineData("web:\n  port: 5000", "web.domain")]
    [InlineData("web:\n  domain: 203.0.113.7", "web.domain")]
    [InlineData("web:\n  domain: https://app.example.com", "web.domain")]
    [InlineData("web:\n  domain: app.example.com:443", "web.domain")]
    [InlineData("web:\n  domain: intranet", "web.domain")]
    [InlineData("web:\n  domain: app.example.com\n  port: 0", "web.port")]
    [InlineData("web:\n  domain: app.example.com\n  port: 47318", "web.port")]
    public void Web_settings_that_cannot_be_used_are_refused(string yaml, string setting)
    {
        Directory.CreateDirectory(_home.Paths.Home);
        File.WriteAllText(_home.Paths.ConfigFile, yaml);

        Assert.Contains(setting, Assert.Throws<InvalidDataException>(() => EnkiduConfig.Load(_home.Paths)).Message);
    }
}
