using PocketPilot.Core;
using Xunit;

namespace PocketPilot.Runtime.Tests;

public sealed class AppConfigTests
{
    [Fact]
    public void Load_Succeeds_WithoutTelegramCredentials()
    {
        Dictionary<string, string?> prev = ClearEnv(
            "TELEGRAM_BOT_TOKEN",
            "TELEGRAM_ALLOWED_CHAT_ID",
            "TELEGRAM_ALLOWED_USER_ID",
            "ALLOWED_ROOTS",
            "AGENT_REMOTE_NO_DOTENV");

        try
        {
            Environment.SetEnvironmentVariable("AGENT_REMOTE_NO_DOTENV", "1");
            AppConfig config = AppConfig.Load([], loadDotEnv: false);

            Assert.Null(config.Telegram);
            Assert.NotEmpty(config.AllowedRoots);
            Assert.NotEmpty(config.IpcEndpoint);
        }
        finally
        {
            RestoreEnv(prev);
        }
    }

    [Fact]
    public void Load_Throws_OnPartialTelegramConfiguration()
    {
        Dictionary<string, string?> prev = ClearEnv(
            "TELEGRAM_BOT_TOKEN",
            "TELEGRAM_ALLOWED_CHAT_ID",
            "TELEGRAM_ALLOWED_USER_ID",
            "AGENT_REMOTE_NO_DOTENV");

        try
        {
            Environment.SetEnvironmentVariable("AGENT_REMOTE_NO_DOTENV", "1");
            Environment.SetEnvironmentVariable("TELEGRAM_BOT_TOKEN", "test-token");

            ConfigException ex = Assert.Throws<ConfigException>(() => AppConfig.Load([], loadDotEnv: false));
            Assert.Contains("TELEGRAM_ALLOWED_CHAT_ID", ex.Message);
            Assert.Contains("TELEGRAM_ALLOWED_USER_ID", ex.Message);
        }
        finally
        {
            RestoreEnv(prev);
        }
    }

    private static Dictionary<string, string?> ClearEnv(params string[] keys)
    {
        Dictionary<string, string?> prev = new();
        foreach (string key in keys)
        {
            prev[key] = Environment.GetEnvironmentVariable(key);
            Environment.SetEnvironmentVariable(key, null);
        }
        return prev;
    }

    private static void RestoreEnv(Dictionary<string, string?> prev)
    {
        foreach ((string key, string? val) in prev)
            Environment.SetEnvironmentVariable(key, val);
    }
}
