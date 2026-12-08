using System.Buffers;

namespace FireChart.FhirCorsProxy.Rewriting;

// Replaces addresses in a text that comes in parts. It keeps the end of a part back until it knows that no address began there
internal sealed class AddressRewriter(AddressMap map)
{
    private byte[] _held = [];

    private static ReadOnlySpan<byte> Scheme => "http"u8;

    public void Write(ReadOnlySpan<byte> part, IBufferWriter<byte> output, bool isLast)
    {
        if (map.Rules.Count == 0)
        {
            output.Write(part);
            return;
        }

        byte[]? rented = null;
        ReadOnlySpan<byte> text = part;
        if (_held.Length > 0)
        {
            rented = ArrayPool<byte>.Shared.Rent(_held.Length + part.Length);
            _held.CopyTo(rented, 0);
            part.CopyTo(rented.AsSpan(_held.Length));
            text = rented.AsSpan(0, _held.Length + part.Length);
        }

        // An address that begins before the limit has its whole length and what follows it in the text
        var limit = isLast ? text.Length : Math.Max(0, text.Length - map.Hold);
        var position = 0;
        while (position < limit)
        {
            var found = text[position..].IndexOf(Scheme);
            if (found < 0 || position + found >= limit)
            {
                break;
            }

            var start = position + found;
            output.Write(text[position..start]);

            var rule = RuleAt(text[start..]);
            if (rule is null)
            {
                output.Write(Scheme);
                position = start + Scheme.Length;
            }
            else
            {
                output.Write(rule.To);
                position = start + rule.From.Length;
            }
        }

        var keptFrom = Math.Max(position, limit);
        output.Write(text[position..keptFrom]);
        _held = text[keptFrom..].ToArray();

        if (rented is not null)
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    private AddressMap.Rule? RuleAt(ReadOnlySpan<byte> text)
    {
        foreach (var rule in map.Rules)
        {
            if (text.StartsWith(rule.From) && EndsAddress(text[rule.From.Length..], rule.IsEncoded))
            {
                return rule;
            }
        }

        return null;
    }

    // https://host/fhir is not the beginning of https://host/fhir2, of https://host/fhir.old or of https://host:8443
    private static bool EndsAddress(ReadOnlySpan<byte> after, bool isEncoded)
    {
        if (after.IsEmpty)
        {
            return true;
        }

        var next = (char)after[0];
        if (IsOfName(next) || next == ':')
        {
            return false;
        }

        if (next != '%')
        {
            return true;
        }

        if (!isEncoded || after.Length < AddressMap.Lookahead || !TryHex(after[1], after[2], out var decoded))
        {
            return false;
        }

        return !IsOfName(decoded) && decoded != ':' && decoded != '%';
    }

    private static bool IsOfName(char character) => char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.' or '~';

    private static bool TryHex(byte high, byte low, out char decoded)
    {
        decoded = default;
        if (!char.IsAsciiHexDigit((char)high) || !char.IsAsciiHexDigit((char)low))
        {
            return false;
        }

        decoded = (char)((Hex(high) << 4) | Hex(low));
        return true;
    }

    private static int Hex(byte digit) => digit <= '9' ? digit - '0' : (digit | 0x20) - 'a' + 10;
}
