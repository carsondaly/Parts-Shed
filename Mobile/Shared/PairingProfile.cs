using System;
using System.Linq;

namespace FarmInventory.Shared
{
    public sealed class PairingProfile
    {
        const string Prefix = "farminventory://pair?v=1&server=";
        const string KeyMarker = "&key=";

        public PairingProfile(string address, string accessKey)
        {
            Uri uri;
            try { uri = new Uri(address, UriKind.Absolute); }
            catch (UriFormatException) { throw new FormatException("Enter an HTTPS API address or the Android emulator address."); }
            if (uri.Host.Length == 0 ||
                uri.AbsolutePath != "/" || uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 ||
                (uri.Scheme != Uri.UriSchemeHttps && !(uri.Scheme == Uri.UriSchemeHttp && uri.Host == "10.0.2.2")))
                throw new FormatException("Enter an HTTPS API address or the Android emulator address.");
            if (accessKey.Length < 32 || accessKey.Length > 256 || accessKey.Any(char.IsWhiteSpace))
                throw new FormatException("Enter a valid inventory access key.");

            Address = uri.GetLeftPart(UriPartial.Authority);
            AccessKey = accessKey;
        }

        public string Address { get; private set; }
        public string AccessKey { get; private set; }

        public string ToCode()
        {
            return Prefix + Uri.EscapeDataString(Address) + KeyMarker + Uri.EscapeDataString(AccessKey);
        }

        public static PairingProfile Parse(string code)
        {
            if (code.Length <= 2048 && code.StartsWith(Prefix, StringComparison.Ordinal))
            {
                int separator = code.IndexOf(KeyMarker, Prefix.Length, StringComparison.Ordinal);
                if (separator > Prefix.Length)
                {
                    string address = code.Substring(Prefix.Length, separator - Prefix.Length);
                    string key = code.Substring(separator + KeyMarker.Length);
                    if (address.IndexOfAny(new[] { '&', '#' }) < 0 && key.IndexOfAny(new[] { '&', '#' }) < 0)
                        return new PairingProfile(Uri.UnescapeDataString(address), Uri.UnescapeDataString(key));
                }
            }
            throw new FormatException("Scan the QR code from Farm Parts Inventory desktop Settings.");
        }
    }
}
