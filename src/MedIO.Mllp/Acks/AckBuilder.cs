using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using MedIO.Mllp.Parsing;

namespace MedIO.Mllp.Acks;

/// <summary>
/// Builds original-mode ACK messages: MSH with sender and receiver swapped and a new control ID,
/// MSA with the code and the request's MSH-10, and an ERR segment on failure.
/// </summary>
internal sealed class AckBuilder
{
    private const char SegmentTerminator = '\r';

    private readonly TimeProvider _timeProvider;
    private readonly Func<string> _controlIdFactory;

    public AckBuilder(TimeProvider? timeProvider = null, Func<string>? controlIdFactory = null)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
        _controlIdFactory = controlIdFactory ?? NewControlId;
    }

    /// <summary>Builds the ACK text for <paramref name="request"/>.</summary>
    /// <param name="request">The header of the message being acknowledged.</param>
    /// <param name="code">The acknowledgement code.</param>
    /// <param name="error">Required for <see cref="AckCode.AE"/> and <see cref="AckCode.AR"/>, not allowed for <see cref="AckCode.AA"/>.</param>
    public string Build(Hl7Header request, AckCode code, AckError? error = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!Enum.IsDefined(code))
        {
            throw new ArgumentOutOfRangeException(nameof(code));
        }

        var accepted = code is AckCode.AA or AckCode.CA;
        if (accepted && error is not null)
        {
            throw new ArgumentException("An accept acknowledgement cannot carry an error.", nameof(error));
        }

        if (!accepted && error is null)
        {
            throw new ArgumentException("Error and reject acknowledgements need an error.", nameof(error));
        }

        var sep = request.FieldSeparator;
        var encoding = request.EncodingCharacters;
        var component = encoding.Length > 0 ? encoding[0] : '^';

        var messageType = request.TriggerEvent.Length > 0
            ? string.Join(component, "ACK", request.TriggerEvent, "ACK")
            : "ACK";

        string[] msh =
        [
            "MSH",
            encoding,
            request.ReceivingApplication,
            request.ReceivingFacility,
            request.SendingApplication,
            request.SendingFacility,
            _timeProvider.GetUtcNow().ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture) + "+0000",
            string.Empty,
            messageType,
            _controlIdFactory(),
            request.ProcessingId,
            request.Version,
            string.Empty,
            string.Empty,
            string.Empty,
            string.Empty,
            string.Empty,
            request.CharacterSet,
        ];

        var builder = new StringBuilder();
        AppendSegment(builder, sep, msh);
        AppendSegment(builder, sep, "MSA", code.ToString(), request.ControlId);
        if (error is { } e)
        {
            var errorCode = string.Join(component, Escape(e.Code, request), Escape(e.Text, request), "HL70357");
            AppendSegment(builder, sep, "ERR", string.Empty, string.Empty, errorCode, "E");
        }

        return builder.ToString();
    }

    /// <summary>Builds the ACK and encodes it with <paramref name="encoding"/>, which must be the encoding of the request.</summary>
    public byte[] BuildBytes(Hl7Header request, AckCode code, Encoding encoding, AckError? error = null)
    {
        ArgumentNullException.ThrowIfNull(encoding);
        return encoding.GetBytes(Build(request, code, error));
    }

    private static void AppendSegment(StringBuilder builder, char separator, params string[] fields)
    {
        var count = fields.Length;
        while (count > 1 && fields[count - 1].Length == 0)
        {
            count--;
        }

        for (var i = 0; i < count; i++)
        {
            if (i > 0)
            {
                builder.Append(separator);
            }

            builder.Append(fields[i]);
        }

        builder.Append(SegmentTerminator);
    }

    /// <summary>Applies HL7 escape sequences and replaces control characters so text can never break out of its field or the frame.</summary>
    private static string Escape(string text, Hl7Header request)
    {
        var encoding = request.EncodingCharacters;
        var component = encoding.Length > 0 ? encoding[0] : '^';
        var repetition = encoding.Length > 1 ? encoding[1] : '~';
        var escape = encoding.Length > 2 ? encoding[2] : '\\';
        var subComponent = encoding.Length > 3 ? encoding[3] : '&';

        var builder = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (c == escape)
            {
                builder.Append(escape).Append('E').Append(escape);
            }
            else if (c == request.FieldSeparator)
            {
                builder.Append(escape).Append('F').Append(escape);
            }
            else if (c == component)
            {
                builder.Append(escape).Append('S').Append(escape);
            }
            else if (c == repetition)
            {
                builder.Append(escape).Append('R').Append(escape);
            }
            else if (c == subComponent)
            {
                builder.Append(escape).Append('T').Append(escape);
            }
            else if (char.IsControl(c))
            {
                builder.Append(' ');
            }
            else
            {
                builder.Append(c);
            }
        }

        return builder.ToString();
    }

    private static string NewControlId() => Convert.ToHexString(RandomNumberGenerator.GetBytes(10));
}
