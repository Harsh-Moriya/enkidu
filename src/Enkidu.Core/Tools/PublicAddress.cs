using System.Net;
using System.Net.Sockets;

namespace Enkidu.Core.Tools;

/// <summary>Tells the addresses of the internet from those of this computer and the networks it sits in.</summary>
internal static class PublicAddress
{
    public static bool IsPublic(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        var bytes = address.GetAddressBytes();
        return address.AddressFamily switch
        {
            AddressFamily.InterNetwork => IsPublicV4(bytes),
            AddressFamily.InterNetworkV6 => IsPublicV6(bytes),
            _ => false,
        };
    }

    private static bool IsPublicV4(byte[] a) => !(
        a[0] == 0 // this network
        || a[0] == 10 // private
        || (a[0] == 100 && a[1] is >= 64 and <= 127) // shared by providers
        || a[0] == 127 // this computer
        || (a[0] == 169 && a[1] == 254) // link-local, which includes cloud metadata servers
        || (a[0] == 172 && a[1] is >= 16 and <= 31) // private
        || (a[0] == 192 && a[1] == 0 && a[2] == 0) // reserved for protocols
        || (a[0] == 192 && a[1] == 168) // private
        || (a[0] == 198 && a[1] is 18 or 19) // for testing networks
        || a[0] >= 224); // multicast and reserved

    private static bool IsPublicV6(byte[] a)
    {
        // ::, ::1 and the old form ::a.b.c.d that holds an IPv4 address.
        if (a[..12].All(b => b == 0))
        {
            return false;
        }

        // A translated IPv4 address is as public as that address is: 64:ff9b::/96 and 6to4 (2002::/16).
        if (a[0] == 0x00 && a[1] == 0x64 && a[2] == 0xFF && a[3] == 0x9B && a[4..12].All(b => b == 0))
        {
            return IsPublicV4(a[12..]);
        }

        if (a[0] == 0x20 && a[1] == 0x02)
        {
            return IsPublicV4(a[2..6]);
        }

        return !(
            (a[0] & 0xFE) == 0xFC // unique local
            || (a[0] == 0xFE && (a[1] & 0xC0) is 0x80 or 0xC0) // link-local and the old site-local
            || a[0] == 0xFF // multicast
            || (a[0] == 0x20 && a[1] == 0x01 && a[2] == 0x00 && a[3] == 0x00)); // Teredo tunnels
    }
}
