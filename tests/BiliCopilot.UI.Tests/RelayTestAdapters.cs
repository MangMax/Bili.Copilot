// RelayUpstream moved into Richasy.MpvKernel with the kernel consolidation; the test project
// fakes kernel types instead of referencing the kernel, so the relay plan links against this
// minimal copy of the kernel contract (same constructor validation, URL never logged).

namespace Richasy.MpvKernel.Relay
{
    public sealed class RelayUpstream
    {
        public RelayUpstream(string url, string label)
        {
            if (!IsSupported(url))
            {
                throw new ArgumentException("The upstream address must be an absolute http or https URL.", nameof(url));
            }

            Url = url;
            Label = label ?? string.Empty;
        }

        public string Url { get; }

        public string Label { get; }

        public static bool IsSupported(string? url)
            => Uri.TryCreate(url, UriKind.Absolute, out var uri)
                && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

        public override string ToString() => Label;
    }
}
