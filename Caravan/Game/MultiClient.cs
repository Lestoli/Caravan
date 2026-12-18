using System;
using System.Runtime.InteropServices;
using ECommons.DalamudServices;

namespace Caravan.Game;

/// <summary>
/// The game only lets two copies of itself run on one PC. It enforces that with a named lock that every running
/// copy holds: a third copy sees two locks and refuses to start. Letting go of this copy's lock once it is up and
/// running frees its place, so the next client can start.
/// </summary>
public static class MultiClient
{
    private const string LockName = "6AA83AB5-BAC4-4a36-9F66-A309770760CB_ffxiv_game0";

    /// <summary>Releases this client's lock. Returns how many were released (0 when it was already gone).</summary>
    public static int Release()
    {
        var released = 0;
        var buffer = Marshal.AllocHGlobal(0x2000);
        try
        {
            // A process's handles are small multiples of four. The lock is taken as the game starts, so it is a low one.
            for(var h = 4; h < 0x10000; h += 4)
            {
                var handle = (nint)h;
                // Only ever ask a lock for its name: asking some other kinds of handle can hang.
                if(Describe(handle, 2, buffer) != "Mutant") continue;
                var name = Describe(handle, 1, buffer);
                if(name == null || !name.Contains(LockName, StringComparison.OrdinalIgnoreCase)) continue;
                if(CloseHandle(handle)) released++;
            }
        }
        catch(Exception ex) { Svc.Log.Warning($"Caravan: could not release the game's two-client lock: {ex.Message}"); }
        finally { Marshal.FreeHGlobal(buffer); }
        if(released > 0) Svc.Log.Information($"Caravan: released the game's two-client lock ({released}), so another client can start.");
        return released;
    }

    /// <summary>Kind 2 = what type of thing the handle is, kind 1 = its name. Null when it has none or is not a handle.</summary>
    private static string? Describe(nint handle, int kind, nint buffer)
    {
        if(NtQueryObject(handle, kind, buffer, 0x2000, out _) != 0) return null;
        // Both answers start with a counted string: its length in bytes, then (8 bytes in) where its text is.
        var bytes = (ushort)Marshal.ReadInt16(buffer);
        var text = Marshal.ReadIntPtr(buffer, 8);
        return bytes == 0 || text == nint.Zero ? null : Marshal.PtrToStringUni(text, bytes / 2);
    }

    [DllImport("ntdll.dll")] private static extern int NtQueryObject(nint handle, int kind, nint buffer, int length, out int returned);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool CloseHandle(nint handle);
}
