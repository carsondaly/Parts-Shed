using System;
using System.Linq;

namespace FarmInventory.Shared
{
    public sealed class PairingProfile
    {
        const string Prefix = "farminventory://pair?v=1&server=";
        const string KeyMarker = "&key=";
        const string EditKeyMarker = "&editkey=";

        public PairingProfile(string address, string accessKey, string editKey = null)
        {
            Uri uri;
            try { uri = new Uri(address, UriKind.Absolute); }
            catch (UriFormatException) { throw new FormatException("Enter an HTTPS API address or the Android emulator address."); }
            if (uri.Host.Length == 0 ||
                uri.AbsolutePath != "/" || uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 ||
                (uri.Scheme != Uri.UriSchemeHttps && !(uri.Scheme == Uri.UriSchemeHttp && uri.Host == "10.0.2.2")))
                throw new FormatException("Enter an HTTPS API address or the Android emulator address.");
            if (!ValidKey(accessKey))
                throw new FormatException("Enter a valid inventory access key.");
            if (!string.IsNullOrEmpty(editKey) && (!ValidKey(editKey) || editKey == accessKey))
                throw new FormatException("Enter a valid inventory editing key.");

            Address = uri.GetLeftPart(UriPartial.Authority);
            AccessKey = accessKey;
            EditKey = string.IsNullOrEmpty(editKey) ? null : editKey;
        }

        public string Address { get; private set; }
        public string AccessKey { get; private set; }
        public string EditKey { get; private set; }

        static bool ValidKey(string key)
        {
            return key != null && key.Length >= 32 && key.Length <= 256 && !key.Any(char.IsWhiteSpace);
        }

        public string ToCode()
        {
            string code = Prefix + Uri.EscapeDataString(Address) + KeyMarker + Uri.EscapeDataString(AccessKey);
            if (EditKey != null) code += EditKeyMarker + Uri.EscapeDataString(EditKey);
            return code;
        }

        public static PairingProfile Parse(string code)
        {
            if (code != null && code.Length <= 2048 && code.StartsWith(Prefix, StringComparison.Ordinal))
            {
                int separator = code.IndexOf(KeyMarker, Prefix.Length, StringComparison.Ordinal);
                if (separator > Prefix.Length)
                {
                    string address = code.Substring(Prefix.Length, separator - Prefix.Length);
                    string rest = code.Substring(separator + KeyMarker.Length);
                    int edit = rest.IndexOf(EditKeyMarker, StringComparison.Ordinal);
                    string key = edit < 0 ? rest : rest.Substring(0, edit);
                    string editKey = edit < 0 ? null : rest.Substring(edit + EditKeyMarker.Length);
                    if (address.IndexOfAny(new[] { '&', '#' }) < 0 && key.IndexOfAny(new[] { '&', '#' }) < 0 &&
                        (editKey == null || editKey.IndexOfAny(new[] { '&', '#' }) < 0))
                        return new PairingProfile(Uri.UnescapeDataString(address), Uri.UnescapeDataString(key),
                            editKey == null ? null : Uri.UnescapeDataString(editKey));
                }
            }
            throw new FormatException("Scan the QR code from Parts Shed desktop Settings.");
        }
    }
}
