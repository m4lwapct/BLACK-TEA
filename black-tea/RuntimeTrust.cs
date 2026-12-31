// BLACK-TEA | GPL-3.0-or-later
using System.Diagnostics;
using System.IO;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;

namespace BlackTea;

internal static class RuntimeTrust
{
    [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)]
    struct FileInfoNative {
        public uint Size;
        [MarshalAs(UnmanagedType.LPWStr)] public string Path;
        public IntPtr Handle, Subject;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct TrustData {
        public uint Size;
        public IntPtr Callback, Client;
        public uint UI, Revocation, Kind;
        public IntPtr File;
        public uint Action;
        public IntPtr State, Url;
        public uint Flags, Context;
        public IntPtr Signature;
    }
    [DllImport("wintrust.dll",ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern int WinVerifyTrust(IntPtr window,ref Guid action,ref TrustData data);

    internal static bool Signed(string path,string publisher)
    {
        if(string.IsNullOrEmpty(publisher) || !File.Exists(path))return false;
        using var held=File.OpenRead(path);
        var file=new FileInfoNative {Size=(uint)Marshal.SizeOf<FileInfoNative>(),Path=Path.GetFullPath(path)};
        var action=new Guid("00AAC56B-CD44-11D0-8CC2-00C04FC295EE");
        var data=new TrustData { Size=(uint)Marshal.SizeOf<TrustData>(), UI=2, Kind=1,
            File=Marshal.AllocHGlobal((int)file.Size),Action=1,Flags=0x80 };
        try {
            Marshal.StructureToPtr(file,data.File,false);
            if(WinVerifyTrust(new IntPtr(-1),ref action,ref data)!=0)return false;
            using var cert=new X509Certificate2(X509Certificate.CreateFromSignedFile(path));
            return cert.GetNameInfo(X509NameType.SimpleName,false).Equals(publisher,StringComparison.OrdinalIgnoreCase);
        } catch(System.Security.Cryptography.CryptographicException) { return false; }
        finally {
            if(data.State!=IntPtr.Zero) {
                data.Action=2;
                WinVerifyTrust(new IntPtr(-1),ref action,ref data);
            }
            Marshal.DestroyStructure<FileInfoNative>(data.File);
            Marshal.FreeHGlobal(data.File);
        }
    }

    // Only installed vendor binaries with a known ABI and matching product
    // identity can be used as alternate versions. Downloads remain pinned.
    internal static bool Compatible(string file,string relative)
    {
        try {
            using var held=File.OpenRead(file);
            using var pe=new PEReader(held);
            if(pe.PEHeaders.CoffHeader.Machine!=System.Reflection.PortableExecutable.Machine.Amd64 ||
                (pe.PEHeaders.CoffHeader.Characteristics&Characteristics.Dll)==0)return false;
            var v=FileVersionInfo.GetVersionInfo(file);
            string id=Path.GetFileNameWithoutExtension(relative);
            string? publisher=relative switch {
                @"dlss\nvngx_dlss.dll" when v.FileMajorPart is 3 or 310 && v.ProductName=="NVIDIA Deep Learning SuperSampling"=>"NVIDIA Corporation",
                Engine.RrFile when v.FileMajorPart is 3 or 310 && v.ProductName=="NVIDIA DLSS Ray Reconstruction"=>"NVIDIA Corporation",
                @"dlss\nvngx_latewarp.dll" when v.FileMajorPart==310 && v.InternalName=="Latewarp"=>"NVIDIA Corporation",
                @"streamline\nvngx_dlssg.dll" when v.FileMajorPart==310 && v.InternalName=="DLSS-G"=>"NVIDIA Corporation",
                _ when relative.StartsWith(@"streamline\sl.") && v.FileMajorPart==2 && v.FileMinorPart==14 &&
                   id.Equals(v.InternalName,StringComparison.OrdinalIgnoreCase) && v.ProductName=="NVIDIA STREAMLINE PRODUCTION"=>"NVIDIA Corporation",
                _ when relative.StartsWith(@"xess\") && v.FileMajorPart is 2 or 3 &&
                   Path.GetFileName(relative).Equals(v.OriginalFilename,StringComparison.OrdinalIgnoreCase)=>"Intel Corporation",
                _ when relative.StartsWith(@"fsr\") && v.FileMajorPart is 1 or 2 or 3 or 4 &&
                   Path.GetFileName(relative).Equals(v.OriginalFilename,StringComparison.OrdinalIgnoreCase)=>"Advanced Micro Devices",
                _=>null
            };
            return publisher!=null && Signed(file,publisher);
        } catch(Exception e) when(e is IOException or BadImageFormatException or UnauthorizedAccessException or ArgumentException) {
            return false;
        }
    }
}
