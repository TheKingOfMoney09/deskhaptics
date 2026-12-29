using System.IO;

namespace DeskHaptics;

// Selection is independent of calibration. A missing saved endpoint stays missing
// until it reconnects or the user explicitly picks another one.
public sealed class OutputPicker
{
    readonly string folder;
    readonly string preference;
    string? preferredId;
    DeskProfile? imported;

    public Endpoint[] Devices { get; private set; } = [];
    public Endpoint? Selected { get; private set; }
    public DeskProfile? Profile { get; private set; }
    public bool Missing => preferredId != null && Selected == null;
    public string? Notice { get; private set; }

    public OutputPicker(string runsFolder)
    {
        folder = runsFolder;
        preference = Path.Combine(folder, "haptic-output.txt");
        try
        {
            if (File.Exists(preference))
            {
                string id = File.ReadAllText(preference).Trim();
                if (id.Length > 0) preferredId = id;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Notice = "Could not read the saved device. Choose an output.";
        }
    }

    public void Refresh(Endpoint[] devices)
    {
        Devices = devices;
        Selected = devices.FirstOrDefault(d => d.Id == preferredId);
        Profile = null;
        if (preferredId != null && Selected == null) return;
        try
        {
            Profile = imported != null && Selected?.Id == imported.Speaker.Id
                ? imported with { Speaker = Selected }
                : DeskProfile.Find(Selected == null ? devices : [Selected], folder);
            Selected ??= Profile?.Speaker;
            preferredId ??= Selected?.Id;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Notice = "Could not read local profiles. Basic mode is available.";
        }
    }

    public void Choose(Endpoint output, bool recalibrated = false)
    {
        if (!Devices.Any(d => d.Id == output.Id)) throw new InvalidOperationException("Refresh the playback device list.");
        if (preferredId != output.Id || recalibrated) imported = null;
        preferredId = output.Id;
        Notice = null;
        Refresh(Devices);
        Remember();
    }

    public void Import(string path)
    {
        var loaded = DeskProfile.Load(path, Selected == null ? Devices : [Selected]);
        imported = Profile = loaded;
        Selected = loaded.Speaker;
        preferredId = Selected.Id;
        Notice = null;
        Remember();
    }

    void Remember()
    {
        try
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(preference, preferredId);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Notice = "Could not save your output choice for next time.";
        }
    }
}
