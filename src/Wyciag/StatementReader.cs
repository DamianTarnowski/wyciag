using System.Buffers;
using System.Text;
using Wyciag.Parsing;

namespace Wyciag;

/// <summary>
/// Read one entire bank export. Malformed input returns <see cref="ReadResult.Rejected"/>.
/// Cancellation and stream I/O errors propagate to the caller. Streams are consumed from their
/// current position and remain open. No partial result is published.
/// </summary>
public static class StatementReader
{
    private static readonly ReadOptions Defaults = new();
    private static readonly UTF8Encoding Utf8 = new(true, true);

    // Keep at most one scratch array per size class. Do not retain oversized statement buffers.
    private const int ReuseLimit = 4 * 1024 * 1024;
    private static readonly ArrayPool<char> TextPool = ArrayPool<char>.Create(ReuseLimit, 1);
    private static readonly ArrayPool<byte> StreamPool = ArrayPool<byte>.Create(ReuseLimit, 1);

    /// <summary>Read plain MT940 text or a supported export wrapper.</summary>
    public static ReadResult Mt940(ReadOnlySpan<byte> bytes, ReadOptions? options = null, CancellationToken cancellationToken = default) =>
        Read(bytes, options ?? Defaults, Mt940Reader.Parse, cancellationToken);

    /// <summary>Read a UTF-8 ISO 20022 camt.053 document.</summary>
    public static ReadResult Camt053(ReadOnlySpan<byte> bytes, ReadOptions? options = null, CancellationToken cancellationToken = default) =>
        Read(bytes, options ?? Defaults, CamtReader.Parse, cancellationToken, xml: true);

    /// <summary>Read a delimited table using the supplied column names and number rules.</summary>
    public static ReadResult Csv(ReadOnlySpan<byte> bytes, CsvProfile profile, ReadOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        return Read(bytes, options ?? Defaults, profile.Parse, cancellationToken);
    }

    /// <summary>Buffer and read a bounded, possibly non-seekable MT940 stream.</summary>
    public static ReadResult Mt940(Stream stream, ReadOptions? options = null, CancellationToken cancellationToken = default) =>
        ReadStream(stream, options ?? Defaults, Mt940Reader.Parse, cancellationToken);

    /// <summary>Buffer and read a bounded, possibly non-seekable UTF-8 camt.053 stream.</summary>
    public static ReadResult Camt053(Stream stream, ReadOptions? options = null, CancellationToken cancellationToken = default) =>
        ReadStream(stream, options ?? Defaults, CamtReader.Parse, cancellationToken, xml: true);

    /// <summary>Buffer and read a bounded, possibly non-seekable CSV stream.</summary>
    public static ReadResult Csv(Stream stream, CsvProfile profile, ReadOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        return ReadStream(stream, options ?? Defaults, profile.Parse, cancellationToken);
    }

    /// <summary>Read MT940 with asynchronous I/O followed by a synchronous parse.</summary>
    public static ValueTask<ReadResult> Mt940Async(Stream stream, ReadOptions? options = null, CancellationToken cancellationToken = default) =>
        ReadStreamAsync(stream, options ?? Defaults, Mt940Reader.Parse, cancellationToken);

    /// <summary>Read UTF-8 camt.053 with asynchronous I/O followed by a synchronous parse.</summary>
    public static ValueTask<ReadResult> Camt053Async(Stream stream, ReadOptions? options = null, CancellationToken cancellationToken = default) =>
        ReadStreamAsync(stream, options ?? Defaults, CamtReader.Parse, cancellationToken, xml: true);

    /// <summary>Read CSV with asynchronous I/O followed by a synchronous parse.</summary>
    public static ValueTask<ReadResult> CsvAsync(Stream stream, CsvProfile profile, ReadOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        return ReadStreamAsync(stream, options ?? Defaults, profile.Parse, cancellationToken);
    }

    private static ReadResult Read(ReadOnlySpan<byte> bytes, ReadOptions options, Func<Import, ReadOnlyMemory<char>, bool> parse,
        CancellationToken cancellation, bool xml = false)
    {
        cancellation.ThrowIfCancellationRequested();
        if (!options.IsValid || (xml && options.Encoding != StatementEncoding.Utf8)) return InvalidOptions();
        if (bytes.Length > options.MaxBytes)
            return ByteLimit();
        if (bytes.StartsWith(Utf8.Preamble))
        {
            if (options.Encoding != StatementEncoding.Utf8) return InvalidEncoding();
            bytes = bytes[Utf8.Preamble.Length..];
        }
        if (bytes.IsEmpty) return new ReadResult.Rejected(IssueCode.Empty, default, "file", "The input is empty.");

        char[]? storage = null;
        try
        {
            var encoding = options.Encoding switch
            {
                StatementEncoding.Windows1250 => Legacy(1250),
                StatementEncoding.Latin2 => Legacy(28592),
                StatementEncoding.Dos852 => Legacy(852),
                _ => Utf8
            };
            // The supported encodings never produce more UTF-16 code units than input bytes.
            int capacity = bytes.Length <= ReuseLimit ? bytes.Length : encoding.GetCharCount(bytes);
            storage = TextPool.Rent(capacity);
            int chars = encoding.GetChars(bytes, storage);
            ReadOnlyMemory<char> text = storage.AsMemory(0, chars);
            cancellation.ThrowIfCancellationRequested();
            if (text.Span.Contains('\0')) return InvalidEncoding();
            if (text.Span.IsWhiteSpace())
                return new ReadResult.Rejected(IssueCode.Empty, default, "file", "The input is empty.");
            var import = new Import(options, cancellation);
            if (!parse(import, text) && import.Error is null)
                return new ReadResult.Rejected(IssueCode.Malformed, default, "file", "The import is incomplete.");
            cancellation.ThrowIfCancellationRequested();
            return import.Result();
        }
        catch (DecoderFallbackException)
        {
            return InvalidEncoding();
        }
        finally
        {
            if (storage is not null)
            {
                storage.AsSpan().Clear();
                TextPool.Return(storage);
            }
        }
    }

    private static Encoding Legacy(int codePage) =>
        CodePagesEncodingProvider.Instance.GetEncoding(codePage, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback)!;

    private static ReadResult.Rejected ByteLimit() =>
        new(IssueCode.TooManyBytes, default, "file", "The input exceeds the byte limit.");

    private static ReadResult.Rejected InvalidOptions() =>
        new(IssueCode.InvalidOptions, default, "options", "The input limits or encoding option are outside the supported range.");

    private static ReadResult.Rejected InvalidEncoding() =>
        new(IssueCode.InvalidEncoding, default, "file", "The input is not valid in the selected encoding or contains a NUL character.");

    private static ReadResult ReadStream(Stream stream, ReadOptions options, Func<Import, ReadOnlyMemory<char>, bool> parse,
        CancellationToken cancellation, bool xml = false)
    {
        ArgumentNullException.ThrowIfNull(stream);
        cancellation.ThrowIfCancellationRequested();
        if (!options.IsValid || (xml && options.Encoding != StatementEncoding.Utf8)) return InvalidOptions();
        using var buffer = new InputBuffer(options.MaxBytes);
        do
        {
            cancellation.ThrowIfCancellationRequested();
        } while (buffer.Advance(stream.Read(buffer.Next().Span)));
        return buffer.Overflow ? ByteLimit() : Read(buffer.Data, options, parse, cancellation, xml);
    }

    private static async ValueTask<ReadResult> ReadStreamAsync(Stream stream, ReadOptions options, Func<Import, ReadOnlyMemory<char>, bool> parse,
        CancellationToken cancellation, bool xml = false)
    {
        ArgumentNullException.ThrowIfNull(stream);
        cancellation.ThrowIfCancellationRequested();
        if (!options.IsValid || (xml && options.Encoding != StatementEncoding.Utf8)) return InvalidOptions();
        using var buffer = new InputBuffer(options.MaxBytes);
        do
        {
            cancellation.ThrowIfCancellationRequested();
        } while (buffer.Advance(await stream.ReadAsync(buffer.Next(), cancellation).ConfigureAwait(false)));
        return buffer.Overflow ? ByteLimit() : Read(buffer.Data, options, parse, cancellation, xml);
    }

    // One extra byte distinguishes an input exactly at the limit from a longer stream.
    private sealed class InputBuffer(int maxBytes) : IDisposable
    {
        private byte[] _buffer = StreamPool.Rent(Math.Min(16 * 1024, maxBytes));
        private byte[]? _probe;
        private int _length;
        internal bool Overflow { get; private set; }

        internal ReadOnlySpan<byte> Data => _buffer.AsSpan(0, _length);

        internal Memory<byte> Next()
        {
            // A one-byte overflow probe must not double an already full 128 MiB array.
            if (_length == maxBytes) return _probe ??= new byte[1];
            if (_length == _buffer.Length)
            {
                byte[] larger = StreamPool.Rent(Math.Min(maxBytes, _length * 2));
                _buffer.AsSpan(0, _length).CopyTo(larger);
                ReleaseBuffer();
                _buffer = larger;
            }
            return _buffer.AsMemory(_length, Math.Min(_buffer.Length, maxBytes) - _length);
        }

        internal bool Advance(int count)
        {
            if (count == 0) return false;
            if (_length == maxBytes)
            {
                Overflow = true;
                return false;
            }
            _length += count;
            return true;
        }

        private void ReleaseBuffer()
        {
            _buffer.AsSpan().Clear();
            StreamPool.Return(_buffer);
        }

        public void Dispose()
        {
            if (_probe is not null) _probe[0] = 0;
            ReleaseBuffer();
        }
    }
}
