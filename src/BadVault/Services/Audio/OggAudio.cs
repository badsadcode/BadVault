using System.Buffers.Binary;
using System.IO;
using System.Runtime.InteropServices;
using Concentus;
using NAudio.Wave;
using NVorbis;
using NVorbis.Contracts;
using IPacketProvider = NVorbis.Contracts.IPacketProvider; // there is an obsolete one too

namespace BadVault.Services.Audio;

/// <summary>
/// .ogg and .opus files, which Windows can't play by itself: Vorbis by NVorbis, Opus by Concentus (both plain .NET).
/// What is in the file counts, not its name. No Windows in here, so it can be tested anywhere.
/// </summary>
public static class OggAudio
{
    public static readonly string[] Extensions = [".ogg", ".oga", ".opus"];

    /// <summary>The audio as 32-bit float, or null if it is neither Vorbis nor Opus.</summary>
    /// <exception cref="InvalidDataException">It is, but it's damaged.</exception>
    public static WaveStream? Open(string path)
    {
        var file = Patient.Open(() => new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16));
        try
        {
            var first = new OggPages(file).Next()?.Data ?? [];
            file.Position = 0;
            if (first.AsSpan().StartsWith("OpusHead"u8)) return new OpusStream(file);
            if (first.AsSpan().StartsWith("\u0001vorbis"u8)) return new VorbisStream(file);
            file.Dispose();
            return null;
        }
        catch { file.Dispose(); throw; }
    }
}

/// <summary>
/// A decoder as a stream of float samples. Seeking is only remembered, and done by the next read: that happens on the
/// audio thread, so dragging the seek bar doesn't keep the window waiting for the disk.
/// </summary>
internal abstract class DecodedStream : WaveStream
{
    private long _frame;        // where we are
    private bool _moved;        // …and the decoder isn't there yet
    private bool _broken;

    public sealed override WaveFormat WaveFormat { get; }
    /// <summary>Length in frames (one sample for every channel).</summary>
    protected long Frames { get; init; }

    protected DecodedStream(int rate, int channels) => WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(rate, channels);

    /// <summary>The next samples, whole frames. 0: no more.</summary>
    protected abstract int Decode(Span<float> buffer);
    protected abstract void SeekTo(long frame);

    public override long Length => Frames * BlockAlign;
    public override long Position
    {
        get => _frame * BlockAlign;
        set
        {
            _frame = Math.Clamp(value / BlockAlign, 0, Frames);
            _moved = true;
            _broken = false;
        }
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        int channels = WaveFormat.Channels, done = 0;
        var samples = MemoryMarshal.Cast<byte, float>(buffer[..(buffer.Length / BlockAlign * BlockAlign)]);
        if (Frames > 0) samples = samples[..(int)Math.Min(samples.Length, (Frames - _frame) * channels)];
        try
        {
            if (_moved && !_broken) SeekTo(_frame);
            _moved = false;
            while (done < samples.Length && !_broken)
            {
                int n = Decode(samples[done..]);
                if (n <= 0) break;
                done += n;
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _broken = true; // damaged from here on. The song ends; an error on the audio thread would end all the music.
        }
        _frame += done / channels;
        return done * sizeof(float);
    }

    /// <summary>
    /// Ogg has the speakers as left, centre, right; everything else (and our stereo) has left and right first.
    /// </summary>
    protected static void FrontSpeakersFirst(Span<float> samples, int channels)
    {
        if (channels is < 3 or 4) return;
        for (int i = 0; i + channels <= samples.Length; i += channels) (samples[i + 1], samples[i + 2]) = (samples[i + 2], samples[i + 1]);
    }
}

/// <summary>
/// Ogg Vorbis. NVorbis decodes, but finding a place in the file is done here: its own seeking lands in the wrong spot in
/// some files, and never comes back in others (0.10.5).
/// </summary>
internal sealed class VorbisStream : DecodedStream
{
    private readonly FileStream _file;
    private readonly StreamDecoder _decoder;

    public VorbisStream(FileStream file) : this(file, new Packets(file)) { }
    private VorbisStream(FileStream file, Packets packets) : this(file, packets, new StreamDecoder(packets) { ClipSamples = false }) { }
    private VorbisStream(FileStream file, Packets packets, StreamDecoder decoder) : base(decoder.SampleRate, decoder.Channels)
    {
        _file = file;
        _decoder = decoder;
        packets.FindStart(decoder.SampleRate);
        Frames = packets.GetGranuleCount();
    }

    protected override int Decode(Span<float> buffer)
    {
        int n = _decoder.Read(buffer, 0, buffer.Length);
        FrontSpeakersFirst(buffer[..n], WaveFormat.Channels);
        return n;
    }

    protected override void SeekTo(long frame) => _decoder.SeekTo(frame);

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _decoder.Dispose(); _file.Dispose(); }
        base.Dispose(disposing);
    }

    /// <summary>
    /// The file as NVorbis wants it. It isn't told which packet is the last: after a seek it would cut that one off in the
    /// wrong place. <see cref="DecodedStream"/> stops where the song ends.
    /// </summary>
    private sealed class Packets(FileStream file) : IPacketProvider
    {
        private const int LongestPacket = 4096; // samples one packet can add
        private readonly OggPackets _packets = new(file);
        private readonly Queue<byte[]> _first = new(); // to be read before the others
        private long _dataStart, _firstGranule, _end;
        private int _short, _long; // the two block sizes

        public bool CanSeek => true;
        public int StreamSerial => _packets.Serial;
        public long GetGranuleCount() => _end;

        /// <summary>The headers have been read, so the sound starts here.</summary>
        public void FindStart(int rate)
        {
            _dataStart = _packets.PageEnd;
            file.Position = _dataStart;
            // Normally it counts from 0, but a recording of a live stream can begin anywhere.
            while (_packets.NextPage() is { } page)
                if (page.Granule >= 0) { _firstGranule = page.Granule > 10L * rate && !page.IsLast ? page.Granule : 0; break; }
            _end = Math.Max(0, _packets.LastGranule() - _firstGranule);
            _packets.GoTo(_dataStart);
        }

        private byte[]? Next() => _first.TryDequeue(out var p) || _packets.Next(out p) ? p : null;

        public IPacket? GetNextPacket()
        {
            if (Next() is not { } p) return null;
            if (_long == 0 && p.Length > 28) (_short, _long) = (1 << (p[28] & 15), 1 << (p[28] >> 4)); // the first packet is the header
            return new Packet(p);
        }

        public IPacket? PeekNextPacket()
        {
            if (Next() is not { } p) return null;
            var rest = _first.ToArray();
            _first.Clear();
            foreach (var q in rest.Prepend(p)) _first.Enqueue(q);
            return new Packet(p);
        }

        /// <summary>
        /// Go to the packet before the one with this sample in it: what you hear is always two packets overlapping.
        /// Returns the sample the second one starts with.
        /// </summary>
        public long SeekTo(long sample, int preRoll, GetPacketGranuleCount count)
        {
            _first.Clear();
            long at = 0;
            bool fromStart = true;
            byte[]? last = null;
            if (_packets.FindBefore(_dataStart, sample + _firstGranule - LongestPacket) is { } page)
            {
                last = _packets.GoAfter(page);
                at = page.Granule - _firstGranule;
                fromStart = false;
            }
            else _packets.GoTo(_dataStart);

            byte[]? before = null;
            while (_packets.Next(out var packet))
            {
                int samples = before is null && fromStart ? 0 : count(new Packet(packet)); // the very first one is only there to overlap with
                // Between a long and a short block NVorbis counts up to where they begin to overlap, the file up to the middle.
                if (last is not null && count(new Packet(last)) != _short / 2 && samples == _short / 2) at += (_long - _short) / 4;
                last = null;
                if (before is not null && sample < at + samples)
                {
                    _first.Enqueue(before);
                    _first.Enqueue(packet);
                    return at;
                }
                at += samples;
                before = packet;
            }
            throw new InvalidDataException("The file is damaged");
        }
    }

    private sealed class Packet(byte[] data) : DataPacket
    {
        private int _next;
        protected override int TotalBits => data.Length * 8;
        protected override int ReadNextByte() => _next < data.Length ? data[_next++] : -1;
        public override void Reset() { _next = 0; base.Reset(); }
    }
}

/// <summary>
/// Opus in Ogg (RFC 7845). Always 48 kHz. The file says how many samples at the start are only the encoder warming up,
/// and exactly where the end is; with both cut off, songs follow each other without a gap.
/// </summary>
internal sealed class OpusStream : DecodedStream
{
    private const int Rate = 48000, LongestPacket = 5760;
    private const int WarmUp = 3840; // after a seek: 80 ms until the decoder sounds as if it had played all along

    private readonly FileStream _file;
    private readonly OggPackets _packets;
    private readonly Head _head;
    private readonly int _channels, _preSkip;
    private readonly float _gain;
    private readonly long _firstGranule;

    private Func<byte[], float[], int> _decode = null!;
    private long _at;                                   // samples decoded so far, warming up included
    private long _wanted;                               // samples before this one aren't played
    private readonly float[] _decoded;
    private int _have, _used;                           // frames in _decoded, and how many of them were handed out

    public OpusStream(FileStream file) : this(file, new OggPackets(file)) { }
    private OpusStream(FileStream file, OggPackets packets) : this(file, packets, Head.Read(packets)) { }
    private OpusStream(FileStream file, OggPackets packets, Head head) : base(Rate, head.Channels)
    {
        (_file, _packets, _head) = (file, packets, head);
        (_channels, _preSkip) = (head.Channels, head.PreSkip);
        _gain = (float)Math.Pow(10, head.Gain / 256.0 / 20);
        _decoded = new float[LongestPacket * _channels];

        // Where it starts: normally 0, but a recording of a live stream can begin anywhere.
        packets.GoTo(head.DataStart);
        if (packets.FirstPage(out int samples, DurationOf) is { IsLast: false } first) _firstGranule = Math.Max(0, first.Granule - samples);
        Frames = Math.Max(0, packets.LastGranule() - _firstGranule - _preSkip);
        SeekTo(0);
    }

    /// <summary>A decoder that hasn't heard anything yet. (Concentus' own ResetState leaves it in a state that gives noise.)</summary>
    private void StartDecoder()
    {
        OpusCodecFactory.AttemptToUseNativeLibrary = false; // no searching for an opus.dll on this PC
        if (_head.Mapping is null)
        {
            var decoder = OpusCodecFactory.CreateDecoder(Rate, _channels);
            _decode = (packet, to) => decoder.Decode(packet, to, LongestPacket, false);
        }
        else
        {
            var decoder = OpusCodecFactory.CreateMultiStreamDecoder(Rate, _channels, _head.Streams, _head.Coupled, _head.Mapping);
            _decode = (packet, to) => decoder.DecodeMultistream(packet, to, LongestPacket, false);
        }
    }

    protected override int Decode(Span<float> buffer)
    {
        while (_used == _have)
        {
            if (!_packets.Next(out var packet)) return 0;
            try { _have = _decode(packet, _decoded); }
            catch (OpusException) { _decoded.AsSpan(0, (_have = DurationOf(packet)) * _channels).Clear(); } // one bad packet: a moment of silence
            _used = (int)Math.Clamp(_wanted - _at, 0, _have);
            _at += _have;
        }
        int frames = Math.Min(buffer.Length / _channels, _have - _used);
        var samples = buffer[..(frames * _channels)];
        _decoded.AsSpan(_used * _channels, samples.Length).CopyTo(samples);
        _used += frames;
        if (_gain != 1) foreach (ref float s in samples) s *= _gain;
        FrontSpeakersFirst(samples, _channels);
        return samples.Length;
    }

    protected override void SeekTo(long frame)
    {
        _wanted = frame + _preSkip;
        _have = _used = 0;
        StartDecoder();
        if (_packets.FindBefore(_head.DataStart, _wanted - WarmUp + _firstGranule) is { } page)
        {
            _packets.GoAfter(page);
            _at = page.Granule - _firstGranule;
        }
        else
        {
            _packets.GoTo(_head.DataStart);
            _at = 0;
        }
    }

    /// <summary>How many samples a packet holds: its first byte or two say so (RFC 6716, 3.1).</summary>
    private static int DurationOf(byte[] packet)
    {
        if (packet.Length == 0) return 0;
        int kind = packet[0] >> 3;
        int frame = kind < 12 ? new[] { 480, 960, 1920, 2880 }[kind & 3] : kind < 16 ? 480 << (kind & 1) : 120 << (kind & 3);
        int count = (packet[0] & 3) switch { 0 => 1, 3 => packet.Length > 1 ? packet[1] & 63 : 0, _ => 2 };
        return Math.Min(frame * count, LongestPacket);
    }

    /// <summary>The header: how many channels, how much to cut off, how loud.</summary>
    private sealed record Head(int Channels, int PreSkip, int Gain, int Streams, int Coupled, byte[]? Mapping, long DataStart)
    {
        public static Head Read(OggPackets packets)
        {
            if (!packets.Next(out var h) || h.Length < 19 || h[8] >> 4 != 0 || h[9] == 0) throw Damaged();
            int channels = h[9], streams = 1, coupled = channels - 1;
            byte[]? mapping = null;
            if (h[18] == 0) { if (channels > 2) throw Damaged(); }
            else
            {
                if (h.Length < 21 + channels) throw Damaged();
                (streams, coupled, mapping) = (h[19], h[20], h[21..(21 + channels)]);
            }
            if (!packets.Next(out _)) throw Damaged(); // the tags, with the artwork; the sound begins on the page after them
            return new(channels, BinaryPrimitives.ReadUInt16LittleEndian(h.AsSpan(10)), BinaryPrimitives.ReadInt16LittleEndian(h.AsSpan(16)), streams, coupled, mapping, packets.PageEnd);
        }

        private static InvalidDataException Damaged() => new("The file is damaged");
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _file.Dispose();
        base.Dispose(disposing);
    }
}

/// <summary>The packets of the first song in an Ogg file, put together from its pages.</summary>
internal sealed class OggPackets(FileStream file)
{
    private readonly OggPages _pages = new(file);
    private readonly Queue<byte[]> _ready = new();
    private readonly MemoryStream _partial = new(); // a packet that goes on in the next page
    private bool _inPartial;
    private int? _serial;

    public int Serial => _serial ?? 0;
    /// <summary>Where the page that was read last ends.</summary>
    public long PageEnd { get; private set; }

    public bool Next(out byte[] packet)
    {
        while (!_ready.TryDequeue(out packet!))
        {
            if (NextPage() is not { } page) return false;
            Add(page);
        }
        return true;
    }

    /// <summary>The next page of this song; others (a video's, say) are passed over.</summary>
    public OggPage? NextPage()
    {
        while (_pages.Next() is { } page)
        {
            _serial ??= page.Serial;
            if (page.Serial != _serial) continue;
            PageEnd = file.Position;
            return page;
        }
        return null;
    }

    public long LastGranule() => _pages.LastGranule(Serial);
    public OggPage? FindBefore(long start, long granule) => _pages.FindBefore(start, Serial, granule);

    /// <summary>Carry on from this place in the file.</summary>
    public void GoTo(long offset)
    {
        _ready.Clear();
        _partial.SetLength(0);
        _inPartial = false;
        file.Position = offset;
    }

    /// <summary>Carry on right after the last packet that ends in this page (the next one may have begun in it).</summary>
    /// <returns>That packet, if all of it is in this page.</returns>
    public byte[]? GoAfter(OggPage page)
    {
        GoTo(page.Offset);
        Add(NextPage()!);
        var last = _ready.LastOrDefault();
        _ready.Clear();
        return last;
    }

    /// <summary>The first page from here on where a packet ends, and how long all packets up to there are.</summary>
    public OggPage? FirstPage(out int samples, Func<byte[], int> duration)
    {
        samples = 0;
        while (NextPage() is { } page)
        {
            Add(page);
            samples = _ready.Sum(duration);
            if (page.Granule >= 0) return page;
        }
        return null;
    }

    private void Add(OggPage page)
    {
        int at = 0;
        bool skip = page.Continues && !_inPartial; // the rest of a packet we don't have the start of
        if (!page.Continues) _partial.SetLength(0);
        foreach (byte length in page.Lacing)
        {
            _partial.Write(page.Data, at, length);
            at += length;
            _inPartial = length == 255;
            if (_inPartial) continue;
            if (!skip && _partial.Length > 0) _ready.Enqueue(_partial.ToArray());
            skip = false;
            _partial.SetLength(0);
        }
        if (skip) _inPartial = false;
    }
}

/// <param name="Granule">How many samples there are up to the end of the last packet that ends here; -1 if none does.</param>
/// <param name="Continues">Its first packet began in the page before.</param>
internal sealed record OggPage(long Offset, long Granule, int Serial, bool Continues, bool IsLast, byte[] Lacing, byte[] Data);

/// <summary>Reads the pages of an Ogg file. Damaged ones, and anything in between, are passed over.</summary>
internal sealed class OggPages(Stream file)
{
    private const int HeaderSize = 27, Chunk = 1 << 16;
    private static readonly uint[] CrcTable = Enumerable.Range(0, 256).Select(i =>
    {
        uint r = (uint)i << 24;
        for (int k = 0; k < 8; k++) r = (r & 0x80000000) != 0 ? r << 1 ^ 0x04C11DB7 : r << 1;
        return r;
    }).ToArray();

    /// <summary>The next good page from the stream's position on. Null: there is none.</summary>
    public OggPage? Next(long before = long.MaxValue)
    {
        while (file.Position < before && FindMark())
        {
            long offset = file.Position;
            if (ReadPage(offset) is { } page) return offset < before ? page : null;
            file.Position = offset + 1;
        }
        return null;
    }

    /// <summary>Go to the next "OggS". Nearly always that's right here.</summary>
    private bool FindMark()
    {
        Span<byte> four = stackalloc byte[4];
        long start = file.Position;
        if (file.ReadAtLeast(four, 4, throwOnEndOfStream: false) < 4) return false;
        if (four.SequenceEqual("OggS"u8)) { file.Position = start; return true; }
        var buffer = new byte[Chunk];
        while (true)
        {
            file.Position = start;
            int n = file.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
            int at = buffer.AsSpan(0, n).IndexOf("OggS"u8);
            if (at >= 0) { file.Position = start + at; return true; }
            if (n < buffer.Length) return false;
            start += n - 3;
        }
    }

    private OggPage? ReadPage(long offset)
    {
        var header = new byte[HeaderSize];
        if (file.ReadAtLeast(header, HeaderSize, throwOnEndOfStream: false) < HeaderSize || header[4] != 0) return null;
        var lacing = new byte[header[26]];
        if (file.ReadAtLeast(lacing, lacing.Length, throwOnEndOfStream: false) < lacing.Length) return null;
        var data = new byte[lacing.Sum(l => l)];
        if (file.ReadAtLeast(data, data.Length, throwOnEndOfStream: false) < data.Length) return null;

        uint crc = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(22)), check = 0;
        header.AsSpan(22, 4).Clear();
        foreach (var part in new[] { header, lacing, data })
            foreach (byte b in part) check = check << 8 ^ CrcTable[(check >> 24) ^ b];
        if (check != crc) return null;
        return new(offset, BinaryPrimitives.ReadInt64LittleEndian(header.AsSpan(6)), BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(14)),
            (header[5] & 1) != 0, (header[5] & 4) != 0, lacing, data);
    }

    /// <summary>The sample count at the very end of a song: from its last page.</summary>
    public long LastGranule(int serial)
    {
        for (long end = file.Length; end > 0; end -= Chunk)
        {
            long last = -1;
            file.Position = Math.Max(0, end - Chunk);
            while (Next(before: end) is { } page) if (page.Serial == serial && page.Granule >= 0) last = page.Granule;
            if (last >= 0) return last;
        }
        return 0;
    }

    /// <summary>The last page that ends at or before this sample; null if the song has to be played from its start.</summary>
    public OggPage? FindBefore(long start, int serial, long granule)
    {
        OggPage? best = null;
        OggPage? FromHere(long before) { while (Next(before) is { } p) if (p.Serial == serial && p.Granule >= 0) return p; return null; }
        long low = start, high = file.Length;
        while (high - low > Chunk) // halve what is left until it is a few pages
        {
            long middle = low + (high - low) / 2;
            file.Position = middle;
            if (FromHere(high) is { } page && page.Granule <= granule) { best = page; low = Math.Max(page.Offset, middle); }
            else high = middle;
        }
        file.Position = best?.Offset ?? start;
        while (FromHere(long.MaxValue) is { } page && page.Granule <= granule) best = page;
        return best;
    }
}
