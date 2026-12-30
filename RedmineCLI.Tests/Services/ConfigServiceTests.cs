using System.IO.Abstractions;
using System.IO.Abstractions.TestingHelpers;

using FluentAssertions;

using RedmineCLI.Exceptions;
using RedmineCLI.Models;
using RedmineCLI.Services;
using RedmineCLI.Tests.TestInfrastructure;

using VYaml.Serialization;

namespace RedmineCLI.Tests.Services;

public class ConfigServiceTests
{
    private readonly MockFileSystem _fileSystem;
    private readonly ConfigService _configService;
    private readonly string _configPath;

    public ConfigServiceTests()
    {
        _fileSystem = new MockFileSystem();
        _configService = new ConfigService(_fileSystem);

        // Setup config path based on OS
        _configPath = Environment.OSVersion.Platform == PlatformID.Win32NT
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "redmine", "config.yml")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "redmine", "config.yml");
    }

    [Fact]
    public async Task LoadConfig_Should_ReturnDefaultConfig_When_FileNotExists()
    {
        // Arrange
        // File does not exist in MockFileSystem

        // Act
        var config = await _configService.LoadConfigAsync();

        // Assert
        config.Should().NotBeNull();
        config.CurrentProfile.Should().Be("default");
        config.Profiles.Should().ContainKey("default");
        config.Profiles["default"].Name.Should().Be("default");
        config.Preferences.Should().NotBeNull();
    }

    [Fact]
    public async Task SaveConfig_Should_CreateFile_When_FirstTimeSave()
    {
        // Arrange
        var config = new Config
        {
            CurrentProfile = "default",
            Profiles = new Dictionary<string, Profile>
            {
                ["default"] = new Profile
                {
                    Name = "default",
                    Url = "https://redmine.example.com",
                    DefaultProject = "test-project"
                }
            }
        };

        // Act
        await _configService.SaveConfigAsync(config);

        // Assert
        _fileSystem.File.Exists(_configPath).Should().BeTrue();
        var savedContent = await _fileSystem.File.ReadAllTextAsync(_configPath);
        savedContent.Should().NotBeNullOrEmpty();

        // Verify the file contains expected content (YAML format)
        savedContent.Should().Contain("current_profile: default");
        savedContent.Should().Contain("profiles:");
        savedContent.Should().Contain("  default:");
        savedContent.Should().Contain("url: \"https://redmine.example.com\"");
    }

    [Fact]
    public async Task LoadConfig_Should_ThrowException_When_FileIsCorrupted()
    {
        // Arrange
        var corruptedYaml = "invalid yaml content { ] [";
        _fileSystem.Directory.CreateDirectory(Path.GetDirectoryName(_configPath)!);
        await _fileSystem.File.WriteAllTextAsync(_configPath, corruptedYaml);

        // Act
        var act = async () => await _configService.LoadConfigAsync();

        // Assert
        await act.Should().ThrowAsync<ValidationException>()
            .WithMessage("Failed to load configuration file*");
    }

    [Fact]
    public async Task SwitchProfile_Should_ChangeCurrentProfile_When_ProfileExists()
    {
        // Arrange
        var config = new Config
        {
            CurrentProfile = "default",
            Profiles = new Dictionary<string, Profile>
            {
                ["default"] = new Profile { Name = "default", Url = "https://redmine1.com" },
                ["production"] = new Profile { Name = "production", Url = "https://redmine2.com" }
            }
        };
        await _configService.SaveConfigAsync(config);

        // Act
        await _configService.SwitchProfileAsync("production");

        // Assert
        var updatedConfig = await _configService.LoadConfigAsync();
        updatedConfig.CurrentProfile.Should().Be("production");
    }

    [Fact]
    public async Task CreateProfile_Should_AddNewProfile_When_NameIsUnique()
    {
        // Arrange
        var config = new Config
        {
            CurrentProfile = "default",
            Profiles = new Dictionary<string, Profile>
            {
                ["default"] = new Profile { Name = "default", Url = "https://redmine1.com" }
            }
        };
        await _configService.SaveConfigAsync(config);

        var newProfile = new Profile
        {
            Name = "staging",
            Url = "https://staging.redmine.com",
            DefaultProject = "staging-project"
        };

        // Act
        await _configService.CreateProfileAsync(newProfile);

        // Assert
        var updatedConfig = await _configService.LoadConfigAsync();
        updatedConfig.Profiles.Should().ContainKey("staging");
        updatedConfig.Profiles["staging"].Should().BeEquivalentTo(newProfile);
    }

    [Fact]
    public async Task CreateProfile_Should_ThrowException_When_NameAlreadyExists()
    {
        // Arrange
        var config = new Config
        {
            CurrentProfile = "default",
            Profiles = new Dictionary<string, Profile>
            {
                ["default"] = new Profile { Name = "default", Url = "https://redmine1.com" }
            }
        };
        await _configService.SaveConfigAsync(config);

        var duplicateProfile = new Profile
        {
            Name = "default",
            Url = "https://another.redmine.com"
        };

        // Act
        var act = async () => await _configService.CreateProfileAsync(duplicateProfile);

        // Assert
        await act.Should().ThrowAsync<ValidationException>()
            .WithMessage("Profile 'default' already exists");
    }

    [Fact]
    public async Task SaveConfig_Should_KeepAllProfileSettings()
    {
        // Arrange
        var profile = new Profile
        {
            Name = "work",
            Url = "https://example.com/redmine",
            AuthStorage = AuthStorage.File,
            UserName = "jdoe",
            DefaultProject = "main",
            TimeFormat = TimeFormat.Utc,
            OutputFormat = "json"
        };

        // Act
        await _configService.SaveConfigAsync(new Config { CurrentProfile = "work", Profiles = new() { ["work"] = profile } });

        // Assert
        (await _configService.GetActiveProfileAsync()).Should().BeEquivalentTo(profile);
        var yaml = await _fileSystem.File.ReadAllTextAsync(_configPath);
        yaml.Should().Contain("current_profile: work").And.Contain("auth_storage: file").And.Contain("user_name: jdoe")
            .And.Contain("time_format: utc").And.Contain("output_format: json");
    }

    [Fact]
    public async Task LoadConfig_Should_UseDefaults_When_OptionalKeysAreMissing()
    {
        // Arrange
        _fileSystem.AddFile(_configPath, new MockFileData("current_profile: work\nprofiles:\n  work:\n    url: https://example.com\n"));

        // Act
        var config = await _configService.LoadConfigAsync();

        // Assert
        config.Profiles["work"].Should().BeEquivalentTo(new Profile { Name = "work", Url = "https://example.com" });
        config.Preferences.Should().BeEquivalentTo(new Preferences());
    }

    [Fact]
    public async Task LoadConfig_Should_UseDefaults_When_PreferencesArePartial()
    {
        // Arrange
        _fileSystem.AddFile(_configPath, new MockFileData("preferences:\n  page_size: 50\n  time:\n    format: utc\n"));

        // Act
        var config = await _configService.LoadConfigAsync();

        // Assert
        config.CurrentProfile.Should().Be("default");
        config.Profiles.Should().BeEmpty();
        config.Preferences.Should().BeEquivalentTo(new Preferences { PageSize = 50, Time = new TimeSettings { Format = "utc" } });
    }

    [Fact]
    public async Task LoadConfig_Should_ReadLegacyFormatWithoutKeepingApiKey()
    {
        // Arrange
        _fileSystem.AddFile(_configPath, new MockFileData("""
            currentProfile: work
            profiles:
              work:
                name: work
                url: "https://example.com"
                apiKey: bGVnYWN5LXNlY3JldA==
                defaultProject: main
                userName: jdoe
                TimeFormat: absolute
                outputFormat: json
                preferences: null
            preferences:
              defaultFormat: table
              pageSize: 50
              useColors: true
              dateFormat: "yyyy-MM-dd"
              editor: vim
              timeFormat: "HH:mm"
              time:
                format: utc
                timezone: system
            """));

        // Act
        var config = await _configService.LoadConfigAsync();
        await _configService.SaveConfigAsync(config);

        // Assert
        config.CurrentProfile.Should().Be("work");
        config.Profiles["work"].Should().BeEquivalentTo(new Profile
        {
            Name = "work",
            Url = "https://example.com",
            DefaultProject = "main",
            UserName = "jdoe",
            TimeFormat = TimeFormat.Absolute,
            OutputFormat = "json"
        });
        config.Preferences.PageSize.Should().Be(50);
        config.Preferences.Time.Format.Should().Be("utc");
        (await _fileSystem.File.ReadAllTextAsync(_configPath)).Should().NotContain("bGVnYWN5LXNlY3JldA==");
    }

    [Fact]
    public async Task SaveConfig_Should_WriteSharedKeysAtTopLevelWithoutPreferences()
    {
        // Arrange
        _fileSystem.AddFile(_configPath, new MockFileData("""
            current_profile: work
            profiles:
              work:
                url: https://example.com
                default_project: main
            preferences:
              default_format: json
              page_size: 50
              editor: vim
              time:
                format: utc
                timezone: Asia/Tokyo
            """));

        // Act
        var config = await _configService.LoadConfigAsync();
        await _configService.SaveConfigAsync(config);

        // Assert
        var lines = (await _fileSystem.File.ReadAllTextAsync(_configPath)).ReplaceLineEndings("\n").Split('\n');
        lines.Should().Contain(["time_format: utc", "output_format: json", "page_size: 50", "    default_project: main"]);
        lines.Should().NotContain(line => line.StartsWith("preferences"));
        var reloaded = await _configService.LoadConfigAsync();
        reloaded.Preferences.Should().BeEquivalentTo(config.Preferences);
    }

    [Fact]
    public async Task LoadConfig_Should_ReadFileWrittenByOtherImplementations()
    {
        // Arrange
        _fileSystem.AddFile(_configPath, new MockFileData("""
            current_profile: "work"
            time_format: "absolute"
            output_format: "json"
            page_size: 7
            profiles:
              "work":
                url: "https://example.com"
                auth_storage: "file"
                default_project: "main"
            """));

        // Act
        var config = await _configService.LoadConfigAsync();

        // Assert
        config.Preferences.Time.Format.Should().Be("absolute");
        config.Preferences.DefaultFormat.Should().Be("json");
        config.Preferences.PageSize.Should().Be(7);
        config.Profiles["work"].DefaultProject.Should().Be("main");
    }

    [Fact]
    public async Task LoadConfig_Should_RejectUnknownAuthStorage()
    {
        // Arrange
        _fileSystem.AddFile(_configPath, new MockFileData("current_profile: a\nprofiles:\n  a:\n    url: https://example.com\n    auth_storage: typo\n"));

        // Act
        var act = () => _configService.LoadConfigAsync();

        // Assert
        await act.Should().ThrowAsync<ValidationException>().WithMessage("*Unknown auth_storage 'typo'*");
    }

    [Fact]
    public async Task GetActiveProfile_Should_ReturnActiveProfile_When_ProfileExists()
    {
        // Arrange
        var config = new Config
        {
            CurrentProfile = "production",
            Profiles = new Dictionary<string, Profile>
            {
                ["default"] = new Profile { Name = "default", Url = "https://default.redmine.com" },
                ["production"] = new Profile { Name = "production", Url = "https://prod.redmine.com" }
            }
        };
        await _configService.SaveConfigAsync(config);

        // Act
        var activeProfile = await _configService.GetActiveProfileAsync();

        // Assert
        activeProfile.Should().NotBeNull();
        activeProfile!.Name.Should().Be("production");
        activeProfile.Url.Should().Be("https://prod.redmine.com");
    }

    [Fact]
    public async Task GetActiveProfile_Should_ReturnNull_When_NoCurrentProfile()
    {
        // Arrange
        var config = new Config
        {
            CurrentProfile = "",
            Profiles = new Dictionary<string, Profile>
            {
                ["default"] = new Profile { Name = "default", Url = "https://default.redmine.com" }
            }
        };
        await _configService.SaveConfigAsync(config);

        // Act
        var activeProfile = await _configService.GetActiveProfileAsync();

        // Assert
        activeProfile.Should().BeNull();
    }

    [Fact]
    public async Task GetActiveProfile_Should_ReturnNull_When_CurrentProfileNotFound()
    {
        // Arrange
        var config = new Config
        {
            CurrentProfile = "nonexistent",
            Profiles = new Dictionary<string, Profile>
            {
                ["default"] = new Profile { Name = "default", Url = "https://default.redmine.com" }
            }
        };
        await _configService.SaveConfigAsync(config);

        // Act
        var activeProfile = await _configService.GetActiveProfileAsync();

        // Assert
        activeProfile.Should().BeNull();
    }

    [Fact]
    public async Task DeleteProfile_Should_RemoveProfile_When_ProfileExists()
    {
        // Arrange
        var config = new Config
        {
            CurrentProfile = "default",
            Profiles = new Dictionary<string, Profile>
            {
                ["default"] = new Profile { Name = "default", Url = "https://default.redmine.com" },
                ["production"] = new Profile { Name = "production", Url = "https://prod.redmine.com" }
            }
        };
        await _configService.SaveConfigAsync(config);

        // Act
        await _configService.DeleteProfileAsync("production");

        // Assert
        var updatedConfig = await _configService.LoadConfigAsync();
        updatedConfig.Profiles.Should().NotContainKey("production");
        updatedConfig.Profiles.Should().ContainKey("default");
    }

    [Fact]
    public async Task DeleteProfile_Should_UpdateCurrentProfile_When_DeletingActiveProfile()
    {
        // Arrange
        var config = new Config
        {
            CurrentProfile = "production",
            Profiles = new Dictionary<string, Profile>
            {
                ["default"] = new Profile { Name = "default", Url = "https://default.redmine.com" },
                ["production"] = new Profile { Name = "production", Url = "https://prod.redmine.com" }
            }
        };
        await _configService.SaveConfigAsync(config);

        // Act
        await _configService.DeleteProfileAsync("production");

        // Assert
        var updatedConfig = await _configService.LoadConfigAsync();
        updatedConfig.CurrentProfile.Should().Be("default");
        updatedConfig.Profiles.Should().NotContainKey("production");
    }

    [Fact]
    public async Task DeleteProfile_Should_ClearCurrentProfile_When_DeletingLastProfile()
    {
        // Arrange
        var config = new Config
        {
            CurrentProfile = "default",
            Profiles = new Dictionary<string, Profile>
            {
                ["default"] = new Profile { Name = "default", Url = "https://default.redmine.com" }
            }
        };
        await _configService.SaveConfigAsync(config);

        // Act
        await _configService.DeleteProfileAsync("default");

        // Assert
        var updatedConfig = await _configService.LoadConfigAsync();
        updatedConfig.CurrentProfile.Should().BeEmpty();
        updatedConfig.Profiles.Should().BeEmpty();
    }

    [Fact]
    public async Task DeleteProfile_Should_ThrowException_When_ProfileNotFound()
    {
        // Arrange
        var config = new Config
        {
            CurrentProfile = "default",
            Profiles = new Dictionary<string, Profile>
            {
                ["default"] = new Profile { Name = "default", Url = "https://default.redmine.com" }
            }
        };
        await _configService.SaveConfigAsync(config);

        // Act
        var act = async () => await _configService.DeleteProfileAsync("nonexistent");

        // Assert
        await act.Should().ThrowAsync<ValidationException>()
            .WithMessage("Profile 'nonexistent' not found");
    }

    [Fact]
    public async Task UpdatePreferences_Should_UpdateEditor_When_KeyIsEditor()
    {
        // Arrange
        var config = new Config
        {
            CurrentProfile = "default",
            Profiles = new Dictionary<string, Profile>
            {
                ["default"] = new Profile
                {
                    Name = "default",
                    Url = "https://default.redmine.com",
                    Preferences = new Preferences()
                }
            }
        };
        await _configService.SaveConfigAsync(config);

        // Act
        await _configService.UpdatePreferencesAsync("editor", "vim");

        // Assert
        var updatedConfig = await _configService.LoadConfigAsync();
        updatedConfig.Profiles["default"].Preferences!.Editor.Should().Be("vim");
    }

    [Fact]
    public async Task UpdatePreferences_Should_UpdateDateFormat_When_KeyIsDateFormat()
    {
        // Arrange
        var config = new Config
        {
            CurrentProfile = "default",
            Profiles = new Dictionary<string, Profile>
            {
                ["default"] = new Profile
                {
                    Name = "default",
                    Url = "https://default.redmine.com",
                    Preferences = new Preferences()
                }
            }
        };
        await _configService.SaveConfigAsync(config);

        // Act
        await _configService.UpdatePreferencesAsync("dateformat", "yyyy-MM-dd");

        // Assert
        var updatedConfig = await _configService.LoadConfigAsync();
        updatedConfig.Profiles["default"].Preferences!.DateFormat.Should().Be("yyyy-MM-dd");
    }

    [Fact]
    public async Task UpdatePreferences_Should_UpdateTimeFormat_When_KeyIsTimeFormat()
    {
        // Arrange
        var config = new Config
        {
            CurrentProfile = "default",
            Profiles = new Dictionary<string, Profile>
            {
                ["default"] = new Profile
                {
                    Name = "default",
                    Url = "https://default.redmine.com",
                    Preferences = new Preferences()
                }
            }
        };
        await _configService.SaveConfigAsync(config);

        // Act
        await _configService.UpdatePreferencesAsync("timeformat", "HH:mm:ss");

        // Assert
        var updatedConfig = await _configService.LoadConfigAsync();
        updatedConfig.Profiles["default"].Preferences!.TimeFormat.Should().Be("HH:mm:ss");
    }

    [Fact]
    public async Task UpdatePreferences_Should_UpdatePageSize_When_KeyIsPageSize()
    {
        // Arrange
        var config = new Config
        {
            CurrentProfile = "default",
            Profiles = new Dictionary<string, Profile>
            {
                ["default"] = new Profile
                {
                    Name = "default",
                    Url = "https://default.redmine.com",
                    Preferences = new Preferences()
                }
            }
        };
        await _configService.SaveConfigAsync(config);

        // Act
        await _configService.UpdatePreferencesAsync("pagesize", "50");

        // Assert
        var updatedConfig = await _configService.LoadConfigAsync();
        updatedConfig.Profiles["default"].Preferences!.PageSize.Should().Be(50);
    }

    [Fact]
    public async Task UpdatePreferences_Should_ThrowException_When_PageSizeIsInvalid()
    {
        // Arrange
        var config = new Config
        {
            CurrentProfile = "default",
            Profiles = new Dictionary<string, Profile>
            {
                ["default"] = new Profile
                {
                    Name = "default",
                    Url = "https://default.redmine.com",
                    Preferences = new Preferences()
                }
            }
        };
        await _configService.SaveConfigAsync(config);

        // Act
        var act = async () => await _configService.UpdatePreferencesAsync("pagesize", "invalid");

        // Assert
        await act.Should().ThrowAsync<ValidationException>()
            .WithMessage("PageSize must be a positive integer");
    }

    [Fact]
    public async Task UpdatePreferences_Should_ThrowException_When_PageSizeIsNegative()
    {
        // Arrange
        var config = new Config
        {
            CurrentProfile = "default",
            Profiles = new Dictionary<string, Profile>
            {
                ["default"] = new Profile
                {
                    Name = "default",
                    Url = "https://default.redmine.com",
                    Preferences = new Preferences()
                }
            }
        };
        await _configService.SaveConfigAsync(config);

        // Act
        var act = async () => await _configService.UpdatePreferencesAsync("pagesize", "-10");

        // Assert
        await act.Should().ThrowAsync<ValidationException>()
            .WithMessage("PageSize must be a positive integer");
    }

    [Fact]
    public async Task UpdatePreferences_Should_ThrowException_When_UnknownKey()
    {
        // Arrange
        var config = new Config
        {
            CurrentProfile = "default",
            Profiles = new Dictionary<string, Profile>
            {
                ["default"] = new Profile
                {
                    Name = "default",
                    Url = "https://default.redmine.com",
                    Preferences = new Preferences()
                }
            }
        };
        await _configService.SaveConfigAsync(config);

        // Act
        var act = async () => await _configService.UpdatePreferencesAsync("unknownkey", "value");

        // Assert
        await act.Should().ThrowAsync<ValidationException>()
            .WithMessage("Unknown preference key: unknownkey");
    }

    [Fact]
    public async Task UpdatePreferences_Should_ThrowException_When_NoActiveProfile()
    {
        // Arrange
        var config = new Config
        {
            CurrentProfile = "",
            Profiles = new Dictionary<string, Profile>()
        };
        await _configService.SaveConfigAsync(config);

        // Act
        var act = async () => await _configService.UpdatePreferencesAsync("editor", "vim");

        // Assert
        await act.Should().ThrowAsync<ValidationException>()
            .WithMessage("No active profile is configured");
    }

    [Fact]
    public async Task UpdatePreferences_Should_CreatePreferences_When_PreferencesIsNull()
    {
        // Arrange
        var config = new Config
        {
            CurrentProfile = "default",
            Profiles = new Dictionary<string, Profile>
            {
                ["default"] = new Profile
                {
                    Name = "default",
                    Url = "https://default.redmine.com",
                    Preferences = null
                }
            }
        };
        await _configService.SaveConfigAsync(config);

        // Act
        await _configService.UpdatePreferencesAsync("editor", "nano");

        // Assert
        var updatedConfig = await _configService.LoadConfigAsync();
        updatedConfig.Profiles["default"].Preferences.Should().NotBeNull();
        updatedConfig.Profiles["default"].Preferences!.Editor.Should().Be("nano");
    }

    [Fact]
    public async Task SaveConfig_Should_ThrowException_When_WritePermissionDenied()
    {
        // Arrange
        var config = new Config
        {
            CurrentProfile = "default",
            Profiles = new Dictionary<string, Profile>
            {
                ["default"] = new Profile { Name = "default", Url = "https://test.com" }
            }
        };

        // Simulate permission denied by making the file read-only
        var directory = Path.GetDirectoryName(_configPath)!;
        _fileSystem.Directory.CreateDirectory(directory);
        _fileSystem.File.Create(_configPath).Close();
        _fileSystem.File.SetAttributes(_configPath, FileAttributes.ReadOnly);

        // Act
        var act = async () => await _configService.SaveConfigAsync(config);

        // Assert
        await act.Should().ThrowAsync<ValidationException>()
            .WithMessage("Failed to save configuration file*");
    }

    [Fact]
    public async Task CreateProfile_Should_SetAsCurrentProfile_When_FirstProfile()
    {
        // Arrange
        var emptyConfig = new Config
        {
            CurrentProfile = "",
            Profiles = new Dictionary<string, Profile>(),
            Preferences = new Preferences()
        };
        await _configService.SaveConfigAsync(emptyConfig);

        var newProfile = new Profile
        {
            Name = "first-profile",
            Url = "https://first.redmine.com"
        };

        // Act
        await _configService.CreateProfileAsync(newProfile);

        // Assert
        var updatedConfig = await _configService.LoadConfigAsync();
        updatedConfig.CurrentProfile.Should().Be("first-profile");
        updatedConfig.Profiles.Should().ContainKey("first-profile");
    }

    [Fact]
    public async Task SwitchProfile_Should_ThrowException_When_ProfileNotFound()
    {
        // Arrange
        var config = new Config
        {
            CurrentProfile = "default",
            Profiles = new Dictionary<string, Profile>
            {
                ["default"] = new Profile { Name = "default", Url = "https://test.com" }
            }
        };
        await _configService.SaveConfigAsync(config);

        // Act
        var act = async () => await _configService.SwitchProfileAsync("nonexistent");

        // Assert
        await act.Should().ThrowAsync<ValidationException>()
            .WithMessage("Profile 'nonexistent' not found");
    }

    [Fact]
    public async Task CreateProfile_Should_ThrowException_When_NameIsEmpty()
    {
        // Arrange
        var profileWithEmptyName = new Profile
        {
            Name = "",
            Url = "https://test.com"
        };

        // Act
        var act = async () => await _configService.CreateProfileAsync(profileWithEmptyName);

        // Assert
        await act.Should().ThrowAsync<ValidationException>()
            .WithMessage("Profile name is required");
    }

    [Theory]
    [InlineData("https://env.example.com/", "key", "https://env.example.com", null)]
    [InlineData("https://SAVED.example.com/", "key", "https://saved.example.com", "main")]
    [InlineData("https://env.example.com", null, "https://saved.example.com", "main")]
    [InlineData(null, "key", "https://saved.example.com", "main")]
    public async Task GetActiveProfile_Should_UseEnvironmentUrlOnlyWithEnvironmentKey(
        string? url, string? apiKey, string expectedUrl, string? expectedProject)
    {
        using var _ = new EnvironmentVariableScope("REDMINE_URL", url);
        using var __ = new EnvironmentVariableScope("REDMINE_API_KEY", apiKey);
        await _configService.SaveConfigAsync(new Config
        {
            Profiles = { ["default"] = new Profile { Name = "default", Url = "https://saved.example.com", DefaultProject = "main" } }
        });

        var profile = await _configService.GetActiveProfileAsync();

        profile!.Url.Should().Be(expectedUrl);
        profile.DefaultProject.Should().Be(expectedProject);
    }

    [Fact]
    public async Task GetActiveProfile_Should_RejectInvalidEnvironmentUrl()
    {
        using var _ = new EnvironmentVariableScope("REDMINE_URL", "not a url");
        using var __ = new EnvironmentVariableScope("REDMINE_API_KEY", "key");

        await _configService.Invoking(s => s.GetActiveProfileAsync()).Should().ThrowAsync<ValidationException>().WithMessage("REDMINE_URL is invalid*");
    }
}
