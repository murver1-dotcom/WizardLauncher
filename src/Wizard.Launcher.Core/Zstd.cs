// layer: game | responsibility: zstd decompression for the manifest download protocol
// Идея и обвязка P/Invoke взяты из SS14.Launcher (MIT), переписано под наши нужды.
using System.Buffers;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using SharpZstd.Interop;
using static SharpZstd.Interop.Zstd;

namespace Wizard.Launcher;

internal static class Zstd
{
    // На Windows нативная zstd.dll лежит рядом с exe из пакета SharpZstd.Interop.
    // На Unix/macOS имя библиотеки другое — подсказываем загрузчику.
    [ModuleInitializer]
    public static void Init() => NativeLibrary.SetDllImportResolver(typeof(Zstd).Assembly, Resolve);

    private static IntPtr Resolve(string name, System.Reflection.Assembly assembly, DllImportSearchPath? path)
    {
        if (name != "zstd")
            return IntPtr.Zero;
        if (OperatingSystem.IsLinux())
        {
            if (NativeLibrary.TryLoad("zstd.so", assembly, path, out var handle)
                || NativeLibrary.TryLoad("libzstd.so.1", assembly, path, out handle)
                || NativeLibrary.TryLoad("libzstd.so", assembly, path, out handle))
                return handle;
        }
        else if (OperatingSystem.IsMacOS())
        {
            if (NativeLibrary.TryLoad("libzstd.1.dylib", assembly, path, out var handle))
                return handle;
        }

        return IntPtr.Zero;
    }

    public static unsafe void ThrowIfError(nuint code)
    {
        if (ZSTD_isError(code) != 0)
            throw new InvalidDataException(Marshal.PtrToStringUTF8((IntPtr)ZSTD_getErrorName(code)) ?? "zstd error");
    }
}

internal sealed unsafe class ZstdDecompressor : IDisposable
{
    private ZSTD_DCtx* _context = ZSTD_createDCtx();

    public int Decompress(Span<byte> destination, ReadOnlySpan<byte> source)
    {
        fixed (byte* dst = destination)
        fixed (byte* src = source)
        {
            var written = ZSTD_decompressDCtx(_context, dst, (nuint)destination.Length, src, (nuint)source.Length);
            Zstd.ThrowIfError(written);
            return (int)written;
        }
    }

    public void Dispose()
    {
        if (_context == null)
            return;
        ZSTD_freeDCtx(_context);
        _context = null;
    }
}

// Потоковая распаковка тела ответа, если сервер сжал весь поток (Content-Encoding: zstd).
internal sealed class ZstdDecompressStream : Stream
{
    private readonly Stream _base;
    private readonly byte[] _input;
    private readonly unsafe ZSTD_DCtx* _context;
    private int _position;
    private int _length;
    private bool _disposed;

    public unsafe ZstdDecompressStream(Stream baseStream)
    {
        _base = baseStream;
        _context = ZSTD_createDCtx();
        _input = ArrayPool<byte>.Shared.Rent((int)ZSTD_DStreamInSize());
    }

    public override unsafe int Read(Span<byte> buffer)
    {
        while (true)
        {
            if (_length == 0 || _position == _length)
            {
                _position = 0;
                _length = _base.Read(_input);
                if (_length == 0)
                    return 0;
            }

            fixed (byte* src = _input)
            fixed (byte* dst = buffer)
            {
                var input = new ZSTD_inBuffer { src = src, pos = (nuint)_position, size = (nuint)_length };
                var output = new ZSTD_outBuffer { dst = dst, pos = 0, size = (nuint)buffer.Length };
                var result = ZSTD_decompressStream(_context, &output, &input);
                _position = (int)input.pos;
                Zstd.ThrowIfError(result);
                if (output.pos > 0)
                    return (int)output.pos;
            }
        }
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        while (true)
        {
            if (_length == 0 || _position == _length)
            {
                _position = 0;
                _length = await _base.ReadAsync(_input, cancellationToken);
                if (_length == 0)
                    return 0;
            }

            var read = DecompressInto(buffer.Span);
            if (read > 0)
                return read;
        }
    }

    private unsafe int DecompressInto(Span<byte> buffer)
    {
        fixed (byte* src = _input)
        fixed (byte* dst = buffer)
        {
            var input = new ZSTD_inBuffer { src = src, pos = (nuint)_position, size = (nuint)_length };
            var output = new ZSTD_outBuffer { dst = dst, pos = 0, size = (nuint)buffer.Length };
            var result = ZSTD_decompressStream(_context, &output, &input);
            _position = (int)input.pos;
            Zstd.ThrowIfError(result);
            return (int)output.pos;
        }
    }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() => _base.Flush();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override unsafe void Dispose(bool disposing)
    {
        if (_disposed)
            return;
        _disposed = true;
        ZSTD_freeDCtx(_context);
        if (disposing)
        {
            _base.Dispose();
            ArrayPool<byte>.Shared.Return(_input);
        }
    }
}
