using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Threading.Tasks;

namespace FarmInventory.Shared
{
    internal static class ReleaseUpdates
    {
        const string Repository = "carsondaly/Parts-Shed";
        internal const string WindowsAsset = "Parts-Shed-Windows-Setup.zip";
        internal const string AndroidArm64Asset = "Parts-Shed-Android-arm64.apk";
        internal const string AndroidX64Asset = "Parts-Shed-Android-x64.apk";
        static readonly HttpClient http = CreateClient();

        static HttpClient CreateClient()
        {
            var client = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("PartsShed-Updater/1.0");
            client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
            return client;
        }

        internal static async Task<ReleaseAsset> FindAsync(Version installed, string asset)
        {
            using (var response = await http.GetAsync("https://api.github.com/repos/" + Repository + "/releases/latest").ConfigureAwait(false))
            {
                if (response.StatusCode == HttpStatusCode.NotFound) return ReleaseAsset.None;
                response.EnsureSuccessStatusCode();
                using (var document = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                    return ReadUpdate(document, installed, asset);
            }
        }

        internal static ReleaseAsset ReadUpdate(Stream document, Version installed, string asset)
        {
            var release = new DataContractJsonSerializer(typeof(GitHubRelease)).ReadObject(document) as GitHubRelease;
            if (release == null || release.Draft || release.Prerelease || string.IsNullOrEmpty(release.Tag) ||
                !System.Text.RegularExpressions.Regex.IsMatch(release.Tag, @"\Av(0|[1-9][0-9]{0,8})\.(0|[1-9][0-9]{0,8})\.(0|[1-9][0-9]{0,8})\z"))
                return ReleaseAsset.None;
            var version = new Version(release.Tag.Substring(1));

            var current = new Version(installed.Major, installed.Minor, Math.Max(installed.Build, 0));
            if (version <= current) return ReleaseAsset.None;
            string expected = "https://github.com/" + Repository + "/releases/download/v" + version.ToString(3) + "/" + asset;
            var match = (release.Assets ?? new ReleaseAsset[0]).FirstOrDefault(item => item != null &&
                item.Name == asset && item.Address == expected && item.State == "uploaded" && item.Size > 0);
            if (match == null) return ReleaseAsset.None;
            match.Version = version;
            return match;
        }

        [DataContract]
        sealed class GitHubRelease
        {
            public GitHubRelease() { Tag = ""; Assets = new ReleaseAsset[0]; }
            [DataMember(Name = "tag_name")] public string Tag { get; set; }
            [DataMember(Name = "draft")] public bool Draft { get; set; }
            [DataMember(Name = "prerelease")] public bool Prerelease { get; set; }
            [DataMember(Name = "assets")] public ReleaseAsset[] Assets { get; set; }
        }
    }

    [DataContract]
    internal sealed class ReleaseAsset
    {
        internal static readonly ReleaseAsset None = new ReleaseAsset();
        public ReleaseAsset() { Name = Address = State = Digest = ""; Version = new Version(0, 0, 0); }
        [DataMember(Name = "name")] public string Name { get; set; }
        [DataMember(Name = "browser_download_url")] public string Address { get; set; }
        [DataMember(Name = "state")] public string State { get; set; }
        [DataMember(Name = "size")] public long Size { get; set; }
        [DataMember(Name = "digest")] public string Digest { get; set; }
        public Version Version { get; set; }
    }
}
