// Copyright (c) 2026 Paul Young, K1XM
// SPDX-License-Identifier: BSD-3-Clause
using System;
using System.IO;
using System.Threading;
using System.Text.Json;
using System.Text.Json.Serialization;

// Only PC-side preferences belong here. Never put Mini keyer settings,
// confirmed radio state, subscriptions or WinKey state in this record.
internal sealed record PanelPreferences
{
    public PanelPreferences() { }

    public int Version { get; init; } = 2;
    public ConnectionOptions Connection { get; init; }
    public bool ConnectOnStartup { get; init; }
    public bool ShowTrayIcon { get; init; } = true;
    public bool MinimizeOnStartup { get; init; }
    public bool AlwaysOnTop { get; init; }
    public WindowLocation Position { get; init; }
}

internal sealed record WindowLocation(int X, int Y);

internal sealed class PanelPreferencesStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private static readonly int[] RetryDelays = { 10, 25, 50, 100, 200 };
    private readonly string path;
    private readonly Action<string, string> move;
    private readonly Action<int> delay;

    internal int ReplacementRetries { get; private set; }
    internal int RetriedReplacements { get; private set; }
    internal int RecoveredReplacements { get; private set; }
    internal int ExhaustedReplacements { get; private set; }

    public PanelPreferencesStore(string path) : this(path, (source, destination) => File.Move(source, destination, true), Thread.Sleep)
    {
    }

    // Per-instance injection keeps fault tests independent of production I/O.
    internal PanelPreferencesStore(string path, Action<string, string> move, Action<int> delay)
    {
        this.path = path;
        this.move = move;
        this.delay = delay;
    }

    public static PanelPreferencesStore Default()
    {
        return new PanelPreferencesStore(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SO2RMiniBridge", "preferences.json"));
    }

    public PanelPreferences Load(out string error)
    {
        error = null;
        string operation = "read file";
        try
        {
            string json = File.ReadAllText(path);
            operation = "parse JSON";
            using JsonDocument document = JsonDocument.Parse(json);
            operation = "deserialize preferences";
            PanelPreferences preferences = document.RootElement.Deserialize<PanelPreferences>(JsonOptions);
            if (preferences == null || preferences.Version is not (1 or 2))
            {
                error = "Preferences format not recognized. Using defaults.";
                return new PanelPreferences();
            }
            if (preferences.Connection != null && !Enum.IsDefined(preferences.Connection.Mode))
            {
                error = "Saved logger transport not recognized. Using defaults.";
                return new PanelPreferences();
            }
            // B3C/B3D used StartInTray. Preserve the intent to start compact,
            // but always minimize to the taskbar instead of hiding the window.
            if (preferences.Version == 1)
            {
                bool minimize = document.RootElement.TryGetProperty("StartInTray", out JsonElement oldTray) &&
                    oldTray.ValueKind == JsonValueKind.True;
                preferences = preferences with { Version = 2, MinimizeOnStartup = minimize, ShowTrayIcon = true };
            }
            return preferences;
        }
        catch (FileNotFoundException) { return new PanelPreferences(); }
        catch (DirectoryNotFoundException) { return new PanelPreferences(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException or ArgumentException)
        {
            error = "Could not read preferences. Using defaults: " + DescribeFailure(operation, path, ex);
            return new PanelPreferences();
        }
    }

    public bool Save(PanelPreferences preferences, out string error)
    {
        string temporary = null;
        string operation = "resolve path";
        string affectedPath = path;
        error = null;
        try
        {
            string fullName = Path.GetFullPath(path);
            operation = "create directory";
            affectedPath = Path.GetDirectoryName(fullName);
            Directory.CreateDirectory(affectedPath);
            // Write a complete new file first; a failed write must not
            // truncate the previously saved preferences.
            temporary = fullName + "." + Guid.NewGuid().ToString("N") + ".tmp";
            operation = "serialize preferences";
            affectedPath = temporary;
            string json = JsonSerializer.Serialize(preferences, JsonOptions);
            operation = "write temporary file";
            File.WriteAllText(temporary, json);
            operation = "move temporary file over destination";
            affectedPath = temporary + " -> " + fullName;
            ReplaceWithRetry(temporary, fullName);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException or ArgumentException)
        {
            error = "Could not save preferences: " + DescribeFailure(operation, affectedPath, ex);
            return false;
        }
        finally
        {
            if (temporary != null)
            {
                try { File.Delete(temporary); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    // Windows replacement can briefly fail while another component holds a file.
    // Never remove the destination to work around an access failure. Retry only
    // the move, using the same complete temporary file. Other platforms retain
    // their normal error behavior unless they report these exact HRESULTs.
    private void ReplaceWithRetry(string source, string destination)
    {
        int retries = 0;
        while (true)
        {
            try
            {
                move(source, destination);
                if (retries != 0)
                {
                    RecoveredReplacements++;
                }
                return;
            }
            catch (Exception ex) when (IsRetryableReplacement(ex))
            {
                if (retries == RetryDelays.Length)
                {
                    ExhaustedReplacements++;
                    throw;
                }
                if (retries == 0)
                {
                    RetriedReplacements++;
                }
                ReplacementRetries++;
                delay(RetryDelays[retries++]);
            }
        }
    }

    private static bool IsRetryableReplacement(Exception ex)
    {
        return (ex is IOException or UnauthorizedAccessException) &&
            (unchecked((uint)ex.HResult) is 0x80070005u or 0x80070020u or 0x80070021u);
    }

    private static string DescribeFailure(string operation, string affectedPath, Exception ex)
    {
        return $"{operation}; path: {affectedPath}; {ex.GetType().FullName}; HRESULT=0x{ex.HResult:X8}; {ex.Message}";
    }

}
