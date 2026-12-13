// Copyright (c) Bili Copilot. All rights reserved.

using System.Buffers.Binary;
using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace BiliCopilot.UI.AI.Models;

internal static class ModelIcon
{
    internal const int MaxBytes = 4 * 1024 * 1024;
    internal const int Edge = 96;

    // The store only accepts the small output PNG, never a source URL, path or document.
    internal static byte[]? ReadPng(string? value)
    {
        if (value is not { Length: >= 60 and <= 65536 })
        {
            return null;
        }

        var bytes = new byte[value.Length / 4 * 3];
        if (!Convert.TryFromBase64String(value, bytes, out var length) || length < 45
            || bytes[0] != 0x89 || !bytes.AsSpan(1, 15).SequenceEqual("PNG\r\n\x1a\n\0\0\0\rIHDR"u8)
            || BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(16)) is 0 or > Edge
            || BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(20)) is 0 or > Edge
            || !bytes.AsSpan(length - 8, 4).SequenceEqual("IEND"u8))
        {
            return null;
        }

        return bytes[..length];
    }

    // Only pass bounded, static shapes to Win2D. Reject scripts, styles, external assets and recursive references.
    internal static string ReadSvg(byte[] data)
    {
        using var input = new MemoryStream(data);
        using var reader = XmlReader.Create(input, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = 256 * 1024,
            IgnoreProcessingInstructions = true,
        });
        var root = XElement.Load(reader);
        if (root.Name.LocalName != "svg" || root.Name.NamespaceName is not ("" or "http://www.w3.org/2000/svg"))
        {
            throw new InvalidDataException();
        }

        var count = 0;
        foreach (var node in root.DescendantsAndSelf())
        {
            if (++count > 1024 || node.Ancestors().Skip(32).Any() || node.Name.Namespace != root.Name.Namespace
                || node.Name.LocalName is not ("svg" or "g" or "path" or "rect" or "line" or "circle" or "ellipse" or "polygon"
                    or "polyline" or "defs" or "linearGradient" or "radialGradient" or "stop" or "title" or "desc" or "clipPath"))
            {
                throw new InvalidDataException();
            }

            foreach (var attribute in node.Attributes())
            {
                var name = attribute.Name.LocalName;
                if (name is "href" or "style" or "base" || name.StartsWith("on", StringComparison.OrdinalIgnoreCase)
                    || (attribute.Value.Contains("url", StringComparison.OrdinalIgnoreCase)
                        && !attribute.Value.StartsWith("url(#", StringComparison.Ordinal)))
                {
                    throw new InvalidDataException();
                }
            }
        }

        if (root.Attribute("viewBox") is null)
        {
            root.SetAttributeValue("viewBox", FormattableString.Invariant($"0 0 {Size("width")} {Size("height")}"));
        }

        root.SetAttributeValue("width", "100%");
        root.SetAttributeValue("height", "100%");
        return root.ToString(SaveOptions.DisableFormatting);

        double Size(string name)
            => double.TryParse(root.Attribute(name)?.Value.Replace("px", string.Empty, StringComparison.Ordinal),
                CultureInfo.InvariantCulture, out var size) && size is > 0 and <= 16384 ? size : Edge;
    }
}
