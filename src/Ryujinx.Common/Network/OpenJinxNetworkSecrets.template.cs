namespace Ryujinx.Common.Network
{
    /// <summary>
    /// Template for build-time external network OAuth client IDs.
    /// Official builds bake the real IDs into OpenJinxNetworkSecrets.cs (gitignored) via CI secrets.
    /// </summary>
    public static class OpenJinxNetworkSecrets
    {
        public const string RustendoClientId = "";
        public const string PandoClientId = "";
    }
}
