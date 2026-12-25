using System.ComponentModel;
using System.Runtime.InteropServices;

namespace VoiceLite.Tests
{
    /// <summary>
    /// A second name for the same file. Writing INTO the file shows through it; replacing the file
    /// (temp file + rename) does not. That tells the two apart without cutting the power.
    /// </summary>
    internal static class HardLink
    {
        internal static string Create(string existingPath)
        {
            var link = existingPath + ".link";
            if (!CreateHardLinkW(link, existingPath, System.IntPtr.Zero))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            return link;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CreateHardLinkW(string newName, string existingName, System.IntPtr reserved);
    }
}
