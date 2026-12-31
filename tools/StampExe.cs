using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Build.Framework;

/// <summary>Writes the app's name and icon into the window's program, so that Windows does not call it Electron.</summary>
public class StampExe : Microsoft.Build.Utilities.Task
{
    [Required] public string Exe { get; set; }
    [Required] public string Icon { get; set; }
    [Required] public string Name { get; set; }
    [Required] public string Version { get; set; }

    const int RtIcon = 3, RtGroupIcon = 14, RtVersion = 16;
    delegate bool NameProc(IntPtr module, IntPtr type, IntPtr name, IntPtr param);
    delegate bool LangProc(IntPtr module, IntPtr type, IntPtr name, ushort lang, IntPtr param);
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr LoadLibraryEx(string file, IntPtr none, uint flags);
    [DllImport("kernel32")] static extern bool FreeLibrary(IntPtr module);
    [DllImport("kernel32", CharSet = CharSet.Unicode)] static extern bool EnumResourceNames(IntPtr module, IntPtr type, NameProc each, IntPtr param);
    [DllImport("kernel32", CharSet = CharSet.Unicode)] static extern bool EnumResourceLanguages(IntPtr module, IntPtr type, IntPtr name, LangProc each, IntPtr param);
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr BeginUpdateResource(string file, bool deleteOthers);
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool UpdateResource(IntPtr update, IntPtr type, IntPtr name, ushort lang, byte[] data, int size);
    [DllImport("kernel32", SetLastError = true)] static extern bool EndUpdateResource(IntPtr update, bool discard);

    class Found { public IntPtr Name; public string Text; public ushort Lang; }

    static Found First(IntPtr module, int type)
    {
        Found found = null;
        EnumResourceNames(module, (IntPtr)type, (m, t, name, p) =>
        {
            // A name that is not a number is only valid while the module is loaded.
            found = new Found { Name = name, Text = (long)name >> 16 == 0 ? null : Marshal.PtrToStringUni(name) };
            EnumResourceLanguages(m, t, name, (m2, t2, n2, lang, p2) => { found.Lang = lang; return false; }, IntPtr.Zero);
            return false;
        }, IntPtr.Zero);
        return found;
    }

    public override bool Execute()
    {
        var module = LoadLibraryEx(Exe, IntPtr.Zero, 2);
        if (module == IntPtr.Zero) throw new Win32Exception();
        var group = First(module, RtGroupIcon);
        var version = First(module, RtVersion);
        FreeLibrary(module);

        var update = BeginUpdateResource(Exe, false);
        if (update == IntPtr.Zero) throw new Win32Exception();
        var ico = File.ReadAllBytes(Icon);
        var count = BitConverter.ToUInt16(ico, 4);
        var list = new MemoryStream();
        var w = new BinaryWriter(list);
        w.Write((ushort)0); w.Write((ushort)1); w.Write(count);
        for (var i = 0; i < count; i++)
        {
            var at = 6 + i * 16;
            var image = new byte[BitConverter.ToInt32(ico, at + 8)];
            Array.Copy(ico, BitConverter.ToInt32(ico, at + 12), image, 0, image.Length);
            w.Write(ico, at, 12); w.Write((ushort)(i + 1));
            Put(update, RtIcon, (IntPtr)(i + 1), group.Lang, image);
        }
        var groupName = group.Text == null ? group.Name : Marshal.StringToHGlobalUni(group.Text);
        Put(update, RtGroupIcon, groupName, group.Lang, list.ToArray());
        Put(update, RtVersion, version.Name, version.Lang, VersionBlock());
        if (!EndUpdateResource(update, false)) throw new Win32Exception();
        return true;
    }

    static void Put(IntPtr update, int type, IntPtr name, ushort lang, byte[] data)
    {
        if (!UpdateResource(update, (IntPtr)type, name, lang, data, data.Length)) throw new Win32Exception();
    }

    byte[] VersionBlock()
    {
        var parts = Version.Split('.');
        uint high = (uint)(int.Parse(parts[0]) << 16 | int.Parse(parts[1])), low = (uint)int.Parse(parts[2]) << 16;
        var fixedInfo = new MemoryStream();
        var f = new BinaryWriter(fixedInfo);
        foreach (var v in new uint[] { 0xFEEF04BD, 0x10000, high, low, high, low, 0x3F, 0, 0x40004, 1, 0, 0, 0 }) f.Write(v);
        var strings = new List<byte[]>();
        foreach (var pair in new[] { "FileDescription", Name, "ProductName", Name, "FileVersion", Version, "ProductVersion", Version, "OriginalFilename", Path.GetFileName(Exe) }.AsPairs())
            strings.Add(Block(pair.Key, Encoding.Unicode.GetBytes(pair.Value + "\0"), pair.Value.Length + 1, 1));
        var table = Block("040904b0", null, 0, 1, strings.ToArray());
        var translation = Block("Translation", new byte[] { 0x09, 0x04, 0xB0, 0x04 }, 4, 0);
        return Block("VS_VERSION_INFO", fixedInfo.ToArray(), (int)fixedInfo.Length, 0, Block("StringFileInfo", null, 0, 1, table), Block("VarFileInfo", null, 0, 1, translation));
    }

    static byte[] Block(string key, byte[] value, int valueLength, int type, params byte[][] children)
    {
        var s = new MemoryStream();
        var w = new BinaryWriter(s);
        Action pad = () => { while (s.Length % 4 != 0) w.Write((byte)0); };
        w.Write((ushort)0); w.Write((ushort)valueLength); w.Write((ushort)type);
        w.Write(Encoding.Unicode.GetBytes(key + "\0"));
        pad();
        if (value != null) w.Write(value);
        foreach (var child in children) { pad(); w.Write(child); }
        var data = s.ToArray();
        data[0] = (byte)data.Length; data[1] = (byte)(data.Length >> 8);
        return data;
    }
}

static class Pairs
{
    public static IEnumerable<KeyValuePair<string, string>> AsPairs(this string[] flat)
    {
        for (var i = 0; i + 1 < flat.Length; i += 2) yield return new KeyValuePair<string, string>(flat[i], flat[i + 1]);
    }
}
