// Pure managed WebP decoder, ported from the plain C paths of libwebp 1.6.0.
//
// Copyright (c) 2010, Google Inc. All rights reserved.
//
// Redistribution and use in source and binary forms, with or without
// modification, are permitted provided that the following conditions are
// met:
//
//   * Redistributions of source code must retain the above copyright
//     notice, this list of conditions and the following disclaimer.
//
//   * Redistributions in binary form must reproduce the above copyright
//     notice, this list of conditions and the following disclaimer in
//     the documentation and/or other materials provided with the
//     distribution.
//
//   * Neither the name of Google nor the names of its contributors may
//     be used to endorse or promote products derived from this software
//     without specific prior written permission.
//
// THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS
// "AS IS" AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT
// LIMITED TO, THE IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR
// A PARTICULAR PURPOSE ARE DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT
// HOLDER OR CONTRIBUTORS BE LIABLE FOR ANY DIRECT, INDIRECT, INCIDENTAL,
// SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES (INCLUDING, BUT NOT
// LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES; LOSS OF USE,
// DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON ANY
// THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
// (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
// OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.

#nullable disable

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace Basis.ImagePickup
{
    public sealed class BasisWebPFrame
    {
        public int X;
        public int Y;
        public int Width;
        public int Height;
        public int DurationMilliseconds;
        public bool Blend;
        public bool DisposeToBackground;
        public byte[] Rgba;
    }

    public sealed class BasisWebPImage
    {
        public int CanvasWidth;
        public int CanvasHeight;
        public bool HasAlpha;
        public bool IsAnimated;
        public int LoopCount;
        public uint BackgroundColorBgra;
        public List<BasisWebPFrame> Frames;
    }

    public static class BasisWebPDecoder
    {
        private const uint TagRiff = 0x46464952u;
        private const uint TagWebp = 0x50424557u;
        private const uint TagVp8 = 0x20385056u;
        private const uint TagVp8L = 0x4C385056u;
        private const uint TagVp8X = 0x58385056u;
        private const uint TagAlph = 0x48504C41u;
        private const uint TagAnim = 0x4D494E41u;
        private const uint TagAnmf = 0x464D4E41u;
        private const uint MaxChunkPayload = 0xFFFFFFFFu - 8u - 1u;
        private const int AnimationFlag = 0x02;
        private const int AlphaFlag = 0x10;

        private sealed class FrameSpec
        {
            public int X;
            public int Y;
            public int Duration;
            public bool Blend;
            public bool Dispose;
            public int ImageOffset;
            public int ImageLength;
            public bool Lossless;
            public int AlphaOffset = -1;
            public int AlphaLength;
            public int Width;
            public int Height;
            public bool LosslessAlphaBit;
        }

        public static bool IsWebP(byte[] data)
        {
            return data != null && data.Length >= 12 && ReadLE32(data, 0) == TagRiff && ReadLE32(data, 8) == TagWebp;
        }

        public static bool TryReadInfo(byte[] data, out int canvasWidth, out int canvasHeight, out bool animated, out string error)
        {
            canvasWidth = 0;
            canvasHeight = 0;
            animated = false;
            error = null;
            try
            {
                if (!IsWebP(data))
                {
                    error = "not a WebP file";
                    return false;
                }
                int end = RiffEnd(data);
                if (end < 0)
                {
                    error = "invalid RIFF header";
                    return false;
                }
                int pos = 12;
                if (end - pos < 8)
                {
                    error = "truncated WebP header";
                    return false;
                }
                uint tag = ReadLE32(data, pos);
                uint size = ReadLE32(data, pos + 4);
                int payload = pos + 8;
                long available = Math.Min((long)size, (long)end - payload);
                if (tag == TagVp8X)
                {
                    if (size < 10 || available < 10)
                    {
                        error = "truncated VP8X chunk";
                        return false;
                    }
                    int flags = data[payload];
                    int w = 1 + ReadLE24(data, payload + 4);
                    int h = 1 + ReadLE24(data, payload + 7);
                    if ((long)w * h >= (1L << 32))
                    {
                        error = "canvas too large";
                        return false;
                    }
                    canvasWidth = w;
                    canvasHeight = h;
                    animated = (flags & AnimationFlag) != 0;
                    return true;
                }
                if (tag == TagVp8 || tag == TagVp8L)
                {
                    FrameSpec spec = new FrameSpec();
                    spec.ImageOffset = payload;
                    spec.ImageLength = (int)Math.Max(0, available);
                    spec.Lossless = tag == TagVp8L;
                    if (!ReadFrameHeader(data, spec, size, out error))
                    {
                        return false;
                    }
                    canvasWidth = spec.Width;
                    canvasHeight = spec.Height;
                    return true;
                }
                error = "unsupported WebP chunk layout";
                return false;
            }
            catch (Exception)
            {
                error = "malformed WebP header";
                return false;
            }
        }

        public static bool TryDecode(byte[] data, long maxCanvasPixels, int maxFrames, long maxTotalFramePixels, out BasisWebPImage image, out string error)
        {
            image = null;
            error = null;
            try
            {
                return DecodeInternal(data, maxCanvasPixels, maxFrames, maxTotalFramePixels, out image, out error);
            }
            catch (OutOfMemoryException)
            {
                image = null;
                error = "out of memory while decoding WebP";
                return false;
            }
            catch (Exception)
            {
                image = null;
                error = "malformed WebP data";
                return false;
            }
        }

        public static byte[] ComposeFirstFrame(BasisWebPImage image)
        {
            if (image == null || image.CanvasWidth <= 0 || image.CanvasHeight <= 0)
            {
                return null;
            }
            int cw = image.CanvasWidth;
            int ch = image.CanvasHeight;
            byte[] canvas = new byte[(long)cw * ch * 4];
            if (image.Frames == null || image.Frames.Count == 0)
            {
                return canvas;
            }
            BasisWebPFrame f = image.Frames[0];
            if (f == null || f.Rgba == null || f.Width <= 0 || f.Height <= 0)
            {
                return canvas;
            }
            int x0 = Math.Max(0, f.X);
            int y0 = Math.Max(0, f.Y);
            int x1 = Math.Min(cw, f.X + f.Width);
            int y1 = Math.Min(ch, f.Y + f.Height);
            if (x1 <= x0 || y1 <= y0 || f.Rgba.Length < (long)f.Width * f.Height * 4)
            {
                return canvas;
            }
            int rowBytes = (x1 - x0) * 4;
            for (int y = y0; y < y1; ++y)
            {
                int src = ((y - f.Y) * f.Width + (x0 - f.X)) * 4;
                int dst = (y * cw + x0) * 4;
                Buffer.BlockCopy(f.Rgba, src, canvas, dst, rowBytes);
            }
            return canvas;
        }

        private static bool DecodeInternal(byte[] data, long maxCanvasPixels, int maxFrames, long maxTotalFramePixels, out BasisWebPImage image, out string error)
        {
            image = null;
            error = null;
            if (!IsWebP(data))
            {
                error = "not a WebP file";
                return false;
            }
            int end = RiffEnd(data);
            if (end < 0)
            {
                error = "invalid RIFF header";
                return false;
            }
            int pos = 12;
            if (end - pos < 8)
            {
                error = "truncated WebP header";
                return false;
            }
            List<FrameSpec> specs = new List<FrameSpec>();
            int canvasW;
            int canvasH;
            bool animated = false;
            bool hasAlpha = false;
            int loopCount = 0;
            uint background = 0;
            uint tag = ReadLE32(data, pos);
            uint size = ReadLE32(data, pos + 4);
            if (tag == TagVp8 || tag == TagVp8L)
            {
                if (size > MaxChunkPayload || (long)pos + 8 + size > end)
                {
                    error = "truncated image chunk";
                    return false;
                }
                FrameSpec spec = new FrameSpec();
                spec.ImageOffset = pos + 8;
                spec.ImageLength = (int)size;
                spec.Lossless = tag == TagVp8L;
                if (!ReadFrameHeader(data, spec, size, out error))
                {
                    return false;
                }
                canvasW = spec.Width;
                canvasH = spec.Height;
                if ((long)canvasW * canvasH > maxCanvasPixels)
                {
                    error = "image dimensions exceed the pixel limit";
                    return false;
                }
                specs.Add(spec);
            }
            else if (tag == TagVp8X)
            {
                if (size < 10 || size > MaxChunkPayload || (long)pos + 8 + 10 > end)
                {
                    error = "invalid VP8X chunk";
                    return false;
                }
                int payload = pos + 8;
                int flags = data[payload];
                canvasW = 1 + ReadLE24(data, payload + 4);
                canvasH = 1 + ReadLE24(data, payload + 7);
                if ((long)canvasW * canvasH >= (1L << 32))
                {
                    error = "canvas too large";
                    return false;
                }
                if ((long)canvasW * canvasH > maxCanvasPixels)
                {
                    error = "canvas dimensions exceed the pixel limit";
                    return false;
                }
                bool animFlag = (flags & AnimationFlag) != 0;
                hasAlpha = (flags & AlphaFlag) != 0;
                long next = (long)payload + size + (size & 1);
                bool animSeen = false;
                bool imageSeen = false;
                while (next + 8 <= end)
                {
                    pos = (int)next;
                    uint ctag = ReadLE32(data, pos);
                    uint csize = ReadLE32(data, pos + 4);
                    if (csize > MaxChunkPayload)
                    {
                        error = "invalid chunk size";
                        return false;
                    }
                    long cpayload = pos + 8L;
                    long cend = cpayload + csize;
                    if (cend > end)
                    {
                        error = "truncated chunk";
                        return false;
                    }
                    next = cend + (csize & 1);
                    if (ctag == TagVp8X)
                    {
                        error = "duplicate VP8X chunk";
                        return false;
                    }
                    else if (ctag == TagAlph || ctag == TagVp8 || ctag == TagVp8L)
                    {
                        if (animFlag || animSeen || imageSeen)
                        {
                            error = "unexpected image chunk";
                            return false;
                        }
                        FrameSpec spec = new FrameSpec();
                        int after;
                        if (!ParseImageChunks(data, pos, end, spec, out after, out error))
                        {
                            return false;
                        }
                        if (spec.Width != canvasW || spec.Height != canvasH)
                        {
                            error = "image size does not match the canvas";
                            return false;
                        }
                        specs.Add(spec);
                        imageSeen = true;
                        next = after;
                    }
                    else if (ctag == TagAnim)
                    {
                        if (csize < 6)
                        {
                            error = "invalid ANIM chunk";
                            return false;
                        }
                        if (!animSeen)
                        {
                            background = ReadLE32(data, (int)cpayload);
                            loopCount = data[cpayload + 4] | (data[cpayload + 5] << 8);
                            animSeen = true;
                        }
                    }
                    else if (ctag == TagAnmf)
                    {
                        if (!animSeen)
                        {
                            error = "ANMF chunk before ANIM chunk";
                            return false;
                        }
                        if (csize < 16)
                        {
                            error = "invalid ANMF chunk";
                            return false;
                        }
                        if (animFlag)
                        {
                            int p = (int)cpayload;
                            FrameSpec spec = new FrameSpec();
                            spec.X = 2 * ReadLE24(data, p);
                            spec.Y = 2 * ReadLE24(data, p + 3);
                            spec.Duration = ReadLE24(data, p + 12);
                            int bits = data[p + 15];
                            spec.Dispose = (bits & 1) != 0;
                            spec.Blend = (bits & 2) == 0;
                            int after;
                            if (!ParseImageChunks(data, p + 16, (int)cend, spec, out after, out error))
                            {
                                return false;
                            }
                            if ((long)spec.X + spec.Width > canvasW || (long)spec.Y + spec.Height > canvasH)
                            {
                                error = "animation frame outside the canvas";
                                return false;
                            }
                            specs.Add(spec);
                            if (specs.Count > maxFrames)
                            {
                                error = "too many animation frames";
                                return false;
                            }
                        }
                    }
                }
                if (animFlag)
                {
                    if (specs.Count == 0)
                    {
                        error = "animation has no frames";
                        return false;
                    }
                    animated = true;
                }
                else if (!imageSeen)
                {
                    error = "no image data found";
                    return false;
                }
            }
            else
            {
                error = "unsupported WebP chunk layout";
                return false;
            }

            if (specs.Count > maxFrames)
            {
                error = "too many animation frames";
                return false;
            }
            long totalPixels = 0;
            for (int i = 0; i < specs.Count; ++i)
            {
                totalPixels += (long)specs[i].Width * specs[i].Height;
                if (specs[i].AlphaOffset >= 0 || specs[i].LosslessAlphaBit)
                {
                    hasAlpha = true;
                }
            }
            if (totalPixels > maxTotalFramePixels)
            {
                error = "decoded frames exceed the pixel limit";
                return false;
            }

            BasisWebPImage result = new BasisWebPImage();
            result.CanvasWidth = canvasW;
            result.CanvasHeight = canvasH;
            result.HasAlpha = hasAlpha;
            result.IsAnimated = animated;
            result.LoopCount = animated ? loopCount : 0;
            result.BackgroundColorBgra = animated ? background : 0u;
            result.Frames = new List<BasisWebPFrame>(specs.Count);
            for (int i = 0; i < specs.Count; ++i)
            {
                FrameSpec s = specs[i];
                byte[] rgba = new byte[(long)s.Width * s.Height * 4];
                bool ok;
                if (s.Lossless)
                {
                    ok = WebPLosslessDecoder.DecodeImage(data, s.ImageOffset, s.ImageLength, s.Width, s.Height, rgba, out error);
                }
                else
                {
                    WebPLossyDecoder lossy = new WebPLossyDecoder();
                    ok = lossy.Decode(data, s.ImageOffset, s.ImageLength, s.AlphaOffset, s.AlphaLength, s.Width, s.Height, rgba, out error);
                }
                if (!ok)
                {
                    if (error == null)
                    {
                        error = "malformed WebP image data";
                    }
                    if (animated)
                    {
                        error = "frame " + i + ": " + error;
                    }
                    return false;
                }
                BasisWebPFrame frame = new BasisWebPFrame();
                frame.X = animated ? s.X : 0;
                frame.Y = animated ? s.Y : 0;
                frame.Width = s.Width;
                frame.Height = s.Height;
                frame.DurationMilliseconds = animated ? s.Duration : 0;
                frame.Blend = animated && s.Blend;
                frame.DisposeToBackground = animated && s.Dispose;
                frame.Rgba = rgba;
                result.Frames.Add(frame);
            }
            image = result;
            return true;
        }

        private static bool ParseImageChunks(byte[] data, int start, int limit, FrameSpec spec, out int after, out string error)
        {
            after = limit;
            error = null;
            int p = start;
            if ((long)p + 8 > limit)
            {
                error = "missing image chunk";
                return false;
            }
            uint tag = ReadLE32(data, p);
            uint size = ReadLE32(data, p + 4);
            if (tag == TagAlph)
            {
                if (size > MaxChunkPayload || (long)p + 8 + size > limit)
                {
                    error = "truncated ALPH chunk";
                    return false;
                }
                spec.AlphaOffset = p + 8;
                spec.AlphaLength = (int)size;
                long np = (long)p + 8 + size + (size & 1);
                if (np + 8 > limit)
                {
                    error = "ALPH chunk without image data";
                    return false;
                }
                p = (int)np;
                tag = ReadLE32(data, p);
                size = ReadLE32(data, p + 4);
                if (tag == TagVp8L)
                {
                    error = "ALPH chunk followed by a lossless image";
                    return false;
                }
            }
            if (tag != TagVp8 && tag != TagVp8L)
            {
                error = "missing image chunk";
                return false;
            }
            if (size > MaxChunkPayload || (long)p + 8 + size > limit)
            {
                error = "truncated image chunk";
                return false;
            }
            spec.ImageOffset = p + 8;
            spec.ImageLength = (int)size;
            spec.Lossless = tag == TagVp8L;
            long end = (long)p + 8 + size + (size & 1);
            after = (int)Math.Min(end, (long)limit);
            if (spec.Lossless)
            {
                spec.AlphaOffset = -1;
                spec.AlphaLength = 0;
            }
            return ReadFrameHeader(data, spec, size, out error);
        }

        private static bool ReadFrameHeader(byte[] data, FrameSpec spec, uint chunkSize, out string error)
        {
            error = null;
            int p = spec.ImageOffset;
            if (spec.Lossless)
            {
                if (spec.ImageLength < 5 || data[p] != 0x2f || (data[p + 4] >> 5) != 0)
                {
                    error = "invalid VP8L header";
                    return false;
                }
                uint bits = ReadLE32(data, p + 1);
                spec.Width = (int)(bits & 0x3fff) + 1;
                spec.Height = (int)((bits >> 14) & 0x3fff) + 1;
                spec.LosslessAlphaBit = ((bits >> 28) & 1) != 0;
                return true;
            }
            if (spec.ImageLength < 10)
            {
                error = "truncated VP8 header";
                return false;
            }
            int frameBits = data[p] | (data[p + 1] << 8) | (data[p + 2] << 16);
            if ((frameBits & 1) != 0)
            {
                error = "VP8 data is not a key frame";
                return false;
            }
            if (((frameBits >> 1) & 7) > 3)
            {
                error = "unknown VP8 profile";
                return false;
            }
            if (((frameBits >> 4) & 1) == 0)
            {
                error = "VP8 frame is not displayable";
                return false;
            }
            if ((uint)(frameBits >> 5) >= chunkSize)
            {
                error = "inconsistent VP8 partition size";
                return false;
            }
            if (data[p + 3] != 0x9d || data[p + 4] != 0x01 || data[p + 5] != 0x2a)
            {
                error = "bad VP8 signature";
                return false;
            }
            int w = (data[p + 6] | (data[p + 7] << 8)) & 0x3fff;
            int h = (data[p + 8] | (data[p + 9] << 8)) & 0x3fff;
            if (w == 0 || h == 0)
            {
                error = "zero VP8 dimensions";
                return false;
            }
            spec.Width = w;
            spec.Height = h;
            return true;
        }

        private static int RiffEnd(byte[] data)
        {
            uint size = ReadLE32(data, 4);
            if (size < 12 || size > MaxChunkPayload)
            {
                return -1;
            }
            long end = 8L + size;
            if (end > data.Length)
            {
                end = data.Length;
            }
            return (int)end;
        }

        internal static uint ReadLE32(byte[] d, int p)
        {
            return (uint)(d[p] | (d[p + 1] << 8) | (d[p + 2] << 16) | (d[p + 3] << 24));
        }

        private static int ReadLE24(byte[] d, int p)
        {
            return d[p] | (d[p + 1] << 8) | (d[p + 2] << 16);
        }
    }

    internal sealed class WebPBoolReader
    {
        public ulong Value;
        public uint Range;
        public int Bits;
        public byte[] Buf;
        public int Pos;
        public int End;
        public int Max;
        public bool Eof;

        public void Init(byte[] buf, int start, int size)
        {
            Range = 255 - 1;
            Value = 0;
            Bits = -8;
            Eof = false;
            Buf = buf;
            Pos = start;
            End = start + size;
            Max = size >= 8 ? start + size - 8 + 1 : start;
            LoadNewBytes();
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void LoadNewBytes()
        {
            if (Pos < Max)
            {
                byte[] b = Buf;
                int p = Pos;
                ulong bits = ((ulong)b[p] << 48) | ((ulong)b[p + 1] << 40) | ((ulong)b[p + 2] << 32) | ((ulong)b[p + 3] << 24)
                    | ((ulong)b[p + 4] << 16) | ((ulong)b[p + 5] << 8) | b[p + 6];
                Pos = p + 7;
                Value = bits | (Value << 56);
                Bits += 56;
            }
            else
            {
                LoadFinalBytes();
            }
        }

        private void LoadFinalBytes()
        {
            if (Pos < End)
            {
                Bits += 8;
                Value = Buf[Pos++] | (Value << 8);
            }
            else if (!Eof)
            {
                Value <<= 8;
                Bits += 8;
                Eof = true;
            }
            else
            {
                Bits = 0;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int GetBit(int prob)
        {
            uint range = Range;
            if (Bits < 0)
            {
                LoadNewBytes();
            }
            int pos = Bits;
            uint split = (range * (uint)prob) >> 8;
            uint value = (uint)(Value >> pos);
            int bit;
            if (value > split)
            {
                range -= split;
                Value -= (ulong)(split + 1) << pos;
                bit = 1;
            }
            else
            {
                range = split + 1;
                bit = 0;
            }
            int shift = 7 ^ WebPLossyDecoder.Log2Floor[range];
            range <<= shift;
            Bits -= shift;
            Range = range - 1;
            return bit;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int GetSigned(int v)
        {
            if (Bits < 0)
            {
                LoadNewBytes();
            }
            int pos = Bits;
            uint split = Range >> 1;
            uint value = (uint)(Value >> pos);
            int mask = (int)(split - value) >> 31;
            Bits -= 1;
            Range += (uint)mask;
            Range |= 1;
            Value -= (ulong)((split + 1) & (uint)mask) << pos;
            return (v ^ mask) - mask;
        }

        public int GetValue(int bits)
        {
            int v = 0;
            while (bits-- > 0)
            {
                v |= GetBit(0x80) << bits;
            }
            return v;
        }

        public int GetSignedValue(int bits)
        {
            int value = GetValue(bits);
            return GetValue(1) != 0 ? -value : value;
        }
    }

    internal sealed class WebPLossyDecoder
    {
        private const int Bps = 32;
        private const int YuvSize = Bps * 17 + Bps * 9;
        private const int YOff = Bps * 1 + 8;
        private const int UOff = YOff + Bps * 16 + Bps;
        private const int VOff = UOff + 16;

        internal static readonly byte[] Log2Floor = BuildLog2Floor();
        private static readonly sbyte[] Sclip1 = BuildSclip(1020, -128, 127);
        private static readonly sbyte[] Sclip2 = BuildSclip(112, -16, 15);
        private static readonly byte[] Clip1 = BuildClip1();
        private static readonly int[] BandOffsets = BuildBandOffsets();
        private static readonly byte[] Zigzag = { 0, 1, 4, 8, 5, 2, 3, 6, 9, 12, 13, 10, 7, 11, 14, 15 };
        private static readonly byte[] Cat3 = { 173, 148, 140, 0 };
        private static readonly byte[] Cat4 = { 176, 155, 140, 135, 0 };
        private static readonly byte[] Cat5 = { 180, 157, 141, 134, 130, 0 };
        private static readonly byte[] Cat6 = { 254, 254, 243, 230, 196, 177, 153, 140, 133, 130, 129, 0 };
        private static readonly byte[][] Cat3456 = { Cat3, Cat4, Cat5, Cat6 };
        private static readonly int[] Scan =
        {
            0 + 0 * Bps, 4 + 0 * Bps, 8 + 0 * Bps, 12 + 0 * Bps,
            0 + 4 * Bps, 4 + 4 * Bps, 8 + 4 * Bps, 12 + 4 * Bps,
            0 + 8 * Bps, 4 + 8 * Bps, 8 + 8 * Bps, 12 + 8 * Bps,
            0 + 12 * Bps, 4 + 12 * Bps, 8 + 12 * Bps, 12 + 12 * Bps
        };

        private readonly WebPBoolReader br = new WebPBoolReader();
        private WebPBoolReader[] parts;
        private int numPartsMinusOne;
        private int mbW;
        private int mbH;
        private int width;
        private int height;

        private bool useSegment;
        private bool updateMap;
        private bool absoluteDelta = true;
        private readonly int[] quantizer = new int[4];
        private readonly int[] filterStrength = new int[4];
        private readonly int[] segmentProbs = { 255, 255, 255 };

        private bool simpleFilter;
        private int filterLevel;
        private int sharpness;
        private bool useLfDelta;
        private readonly int[] refLfDelta = new int[4];
        private readonly int[] modeLfDelta = new int[4];
        private int filterType;

        private readonly int[] y1Mat = new int[8];
        private readonly int[] y2Mat = new int[8];
        private readonly int[] uvMat = new int[8];

        private readonly byte[] proba = new byte[4 * 8 * 3 * 11];
        private bool useSkipProba;
        private int skipP;

        private readonly int[] fsLimit = new int[8];
        private readonly int[] fsIlevel = new int[8];
        private readonly int[] fsHev = new int[8];

        private byte[] intraT;
        private readonly byte[] intraL = new byte[4];
        private byte[] nz;
        private byte[] nzDc;

        private bool[] isI4x4;
        private byte[] imodes;
        private byte[] uvMode;
        private byte[] segment;
        private bool[] skipFlag;
        private short[] coeffs;
        private uint[] nonZeroY;
        private uint[] nonZeroUv;
        private int[] fLimit;
        private int[] fIlevel;
        private bool[] fInner;
        private int[] fHev;

        private readonly byte[] yuvB = new byte[YuvSize];
        private byte[] topY;
        private byte[] topU;
        private byte[] topV;
        private byte[] planeY;
        private byte[] planeU;
        private byte[] planeV;
        private int yStride;
        private int uvStride;
        private readonly int[] tmp = new int[16];
        private readonly short[] dcTmp = new short[16];

        public bool Decode(byte[] data, int offset, int length, int alphaOffset, int alphaLength, int expectedWidth, int expectedHeight, byte[] rgba, out string error)
        {
            error = null;
            if (!ParseHeaders(data, offset, length, out error))
            {
                return false;
            }
            if (width != expectedWidth || height != expectedHeight)
            {
                error = "VP8 frame size mismatch";
                return false;
            }
            Allocate();
            PrecomputeFilterStrengths();
            for (int mbY = 0; mbY < mbH; ++mbY)
            {
                WebPBoolReader tokenBr = parts[mbY & numPartsMinusOne];
                for (int mbX = 0; mbX < mbW; ++mbX)
                {
                    ParseIntraMode(mbX);
                }
                if (br.Eof)
                {
                    error = "premature end of VP8 partition 0";
                    return false;
                }
                for (int mbX = 0; mbX < mbW; ++mbX)
                {
                    DecodeMB(mbX, tokenBr);
                    if (tokenBr.Eof)
                    {
                        error = "premature end of VP8 data";
                        return false;
                    }
                }
                nz[0] = 0;
                nzDc[0] = 0;
                intraL[0] = 0;
                intraL[1] = 0;
                intraL[2] = 0;
                intraL[3] = 0;
                ReconstructRow(mbY);
                if (filterType > 0)
                {
                    for (int mbX = 0; mbX < mbW; ++mbX)
                    {
                        DoFilter(mbX, mbY);
                    }
                }
            }
            byte[] alpha = null;
            if (alphaOffset >= 0)
            {
                alpha = new byte[(long)width * height];
                if (!WebPAlphaDecoder.Decode(data, alphaOffset, alphaLength, width, height, alpha, out error))
                {
                    if (error == null)
                    {
                        error = "could not decode alpha data";
                    }
                    return false;
                }
            }
            EmitRgba(rgba, alpha);
            return true;
        }

        private bool ParseHeaders(byte[] data, int offset, int length, out string error)
        {
            error = null;
            if (length < 10)
            {
                error = "truncated VP8 header";
                return false;
            }
            int bits = data[offset] | (data[offset + 1] << 8) | (data[offset + 2] << 16);
            bool keyFrame = (bits & 1) == 0;
            int profile = (bits >> 1) & 7;
            bool show = ((bits >> 4) & 1) != 0;
            int partitionLength = bits >> 5;
            if (profile > 3 || !keyFrame)
            {
                error = "unsupported VP8 frame";
                return false;
            }
            if (!show)
            {
                error = "VP8 frame not displayable";
                return false;
            }
            int buf = offset + 3;
            int bufSize = length - 3;
            if (data[buf] != 0x9d || data[buf + 1] != 0x01 || data[buf + 2] != 0x2a)
            {
                error = "bad VP8 signature";
                return false;
            }
            width = ((data[buf + 4] << 8) | data[buf + 3]) & 0x3fff;
            height = ((data[buf + 6] << 8) | data[buf + 5]) & 0x3fff;
            buf += 7;
            bufSize -= 7;
            mbW = (width + 15) >> 4;
            mbH = (height + 15) >> 4;
            if (partitionLength > bufSize)
            {
                error = "bad VP8 partition length";
                return false;
            }
            br.Init(data, buf, partitionLength);
            buf += partitionLength;
            bufSize -= partitionLength;

            br.GetValue(1);
            br.GetValue(1);
            if (!ParseSegmentHeader())
            {
                error = "cannot parse VP8 segment header";
                return false;
            }
            if (!ParseFilterHeader())
            {
                error = "cannot parse VP8 filter header";
                return false;
            }
            if (!ParsePartitions(data, buf, bufSize))
            {
                error = "cannot parse VP8 partitions";
                return false;
            }
            ParseQuant();
            br.GetValue(1);
            ParseProba();
            return true;
        }

        private bool ParseSegmentHeader()
        {
            useSegment = br.GetValue(1) != 0;
            if (useSegment)
            {
                updateMap = br.GetValue(1) != 0;
                if (br.GetValue(1) != 0)
                {
                    absoluteDelta = br.GetValue(1) != 0;
                    for (int s = 0; s < 4; ++s)
                    {
                        quantizer[s] = br.GetValue(1) != 0 ? br.GetSignedValue(7) : 0;
                    }
                    for (int s = 0; s < 4; ++s)
                    {
                        filterStrength[s] = br.GetValue(1) != 0 ? br.GetSignedValue(6) : 0;
                    }
                }
                if (updateMap)
                {
                    for (int s = 0; s < 3; ++s)
                    {
                        segmentProbs[s] = br.GetValue(1) != 0 ? br.GetValue(8) : 255;
                    }
                }
            }
            else
            {
                updateMap = false;
            }
            return !br.Eof;
        }

        private bool ParseFilterHeader()
        {
            simpleFilter = br.GetValue(1) != 0;
            filterLevel = br.GetValue(6);
            sharpness = br.GetValue(3);
            useLfDelta = br.GetValue(1) != 0;
            if (useLfDelta)
            {
                if (br.GetValue(1) != 0)
                {
                    for (int i = 0; i < 4; ++i)
                    {
                        if (br.GetValue(1) != 0)
                        {
                            refLfDelta[i] = br.GetSignedValue(6);
                        }
                    }
                    for (int i = 0; i < 4; ++i)
                    {
                        if (br.GetValue(1) != 0)
                        {
                            modeLfDelta[i] = br.GetSignedValue(6);
                        }
                    }
                }
            }
            filterType = (filterLevel == 0) ? 0 : simpleFilter ? 1 : 2;
            return !br.Eof;
        }

        private bool ParsePartitions(byte[] data, int buf, int size)
        {
            int bufEnd = buf + size;
            numPartsMinusOne = (1 << br.GetValue(2)) - 1;
            int lastPart = numPartsMinusOne;
            if (size < 3 * lastPart)
            {
                return false;
            }
            parts = new WebPBoolReader[lastPart + 1];
            int sz = buf;
            int partStart = buf + lastPart * 3;
            int sizeLeft = size - lastPart * 3;
            for (int p = 0; p < lastPart; ++p)
            {
                int psize = data[sz] | (data[sz + 1] << 8) | (data[sz + 2] << 16);
                if (psize > sizeLeft)
                {
                    psize = sizeLeft;
                }
                parts[p] = new WebPBoolReader();
                parts[p].Init(data, partStart, psize);
                partStart += psize;
                sizeLeft -= psize;
                sz += 3;
            }
            parts[lastPart] = new WebPBoolReader();
            parts[lastPart].Init(data, partStart, sizeLeft);
            return partStart < bufEnd;
        }

        private static int Clip(int v, int m)
        {
            return v < 0 ? 0 : v > m ? m : v;
        }

        private void ParseQuant()
        {
            int baseQ0 = br.GetValue(7);
            int dqy1Dc = br.GetValue(1) != 0 ? br.GetSignedValue(4) : 0;
            int dqy2Dc = br.GetValue(1) != 0 ? br.GetSignedValue(4) : 0;
            int dqy2Ac = br.GetValue(1) != 0 ? br.GetSignedValue(4) : 0;
            int dquvDc = br.GetValue(1) != 0 ? br.GetSignedValue(4) : 0;
            int dquvAc = br.GetValue(1) != 0 ? br.GetSignedValue(4) : 0;
            for (int i = 0; i < 4; ++i)
            {
                int q;
                if (useSegment)
                {
                    q = quantizer[i];
                    if (!absoluteDelta)
                    {
                        q += baseQ0;
                    }
                }
                else
                {
                    if (i > 0)
                    {
                        y1Mat[i * 2] = y1Mat[0];
                        y1Mat[i * 2 + 1] = y1Mat[1];
                        y2Mat[i * 2] = y2Mat[0];
                        y2Mat[i * 2 + 1] = y2Mat[1];
                        uvMat[i * 2] = uvMat[0];
                        uvMat[i * 2 + 1] = uvMat[1];
                        continue;
                    }
                    q = baseQ0;
                }
                y1Mat[i * 2] = DcTable[Clip(q + dqy1Dc, 127)];
                y1Mat[i * 2 + 1] = AcTable[Clip(q, 127)];
                y2Mat[i * 2] = DcTable[Clip(q + dqy2Dc, 127)] * 2;
                int y2Ac = (AcTable[Clip(q + dqy2Ac, 127)] * 101581) >> 16;
                y2Mat[i * 2 + 1] = y2Ac < 8 ? 8 : y2Ac;
                uvMat[i * 2] = DcTable[Clip(q + dquvDc, 117)];
                uvMat[i * 2 + 1] = AcTable[Clip(q + dquvAc, 127)];
            }
        }

        private void ParseProba()
        {
            for (int i = 0; i < proba.Length; ++i)
            {
                proba[i] = br.GetBit(CoeffsUpdateProba[i]) != 0 ? (byte)br.GetValue(8) : CoeffsProba0[i];
            }
            useSkipProba = br.GetValue(1) != 0;
            if (useSkipProba)
            {
                skipP = br.GetValue(8);
            }
        }

        private void Allocate()
        {
            intraT = new byte[4 * mbW];
            nz = new byte[mbW + 1];
            nzDc = new byte[mbW + 1];
            isI4x4 = new bool[mbW];
            imodes = new byte[mbW * 16];
            uvMode = new byte[mbW];
            segment = new byte[mbW];
            skipFlag = new bool[mbW];
            coeffs = new short[mbW * 384];
            nonZeroY = new uint[mbW];
            nonZeroUv = new uint[mbW];
            fLimit = new int[mbW];
            fIlevel = new int[mbW];
            fInner = new bool[mbW];
            fHev = new int[mbW];
            topY = new byte[mbW * 16];
            topU = new byte[mbW * 8];
            topV = new byte[mbW * 8];
            yStride = mbW * 16;
            uvStride = mbW * 8;
            planeY = new byte[(long)yStride * mbH * 16];
            planeU = new byte[(long)uvStride * mbH * 8];
            planeV = new byte[(long)uvStride * mbH * 8];
        }

        private void PrecomputeFilterStrengths()
        {
            if (filterType <= 0)
            {
                return;
            }
            for (int s = 0; s < 4; ++s)
            {
                int baseLevel;
                if (useSegment)
                {
                    baseLevel = filterStrength[s];
                    if (!absoluteDelta)
                    {
                        baseLevel += filterLevel;
                    }
                }
                else
                {
                    baseLevel = filterLevel;
                }
                for (int i4x4 = 0; i4x4 <= 1; ++i4x4)
                {
                    int idx = s * 2 + i4x4;
                    int level = baseLevel;
                    if (useLfDelta)
                    {
                        level += refLfDelta[0];
                        if (i4x4 != 0)
                        {
                            level += modeLfDelta[0];
                        }
                    }
                    level = (level < 0) ? 0 : (level > 63) ? 63 : level;
                    if (level > 0)
                    {
                        int ilevel = level;
                        if (sharpness > 0)
                        {
                            if (sharpness > 4)
                            {
                                ilevel >>= 2;
                            }
                            else
                            {
                                ilevel >>= 1;
                            }
                            if (ilevel > 9 - sharpness)
                            {
                                ilevel = 9 - sharpness;
                            }
                        }
                        if (ilevel < 1)
                        {
                            ilevel = 1;
                        }
                        fsIlevel[idx] = ilevel;
                        fsLimit[idx] = 2 * level + ilevel;
                        fsHev[idx] = (level >= 40) ? 2 : (level >= 15) ? 1 : 0;
                    }
                    else
                    {
                        fsLimit[idx] = 0;
                        fsIlevel[idx] = 0;
                        fsHev[idx] = 0;
                    }
                }
            }
        }

        private void ParseIntraMode(int mbX)
        {
            int top = 4 * mbX;
            if (updateMap)
            {
                segment[mbX] = (byte)(br.GetBit(segmentProbs[0]) == 0
                    ? br.GetBit(segmentProbs[1])
                    : br.GetBit(segmentProbs[2]) + 2);
            }
            else
            {
                segment[mbX] = 0;
            }
            if (useSkipProba)
            {
                skipFlag[mbX] = br.GetBit(skipP) != 0;
            }
            bool i4 = br.GetBit(145) == 0;
            isI4x4[mbX] = i4;
            int modeBase = mbX * 16;
            if (!i4)
            {
                int ymode = br.GetBit(156) != 0
                    ? (br.GetBit(128) != 0 ? 1 : 3)
                    : (br.GetBit(163) != 0 ? 2 : 0);
                imodes[modeBase] = (byte)ymode;
                for (int i = 0; i < 4; ++i)
                {
                    intraT[top + i] = (byte)ymode;
                    intraL[i] = (byte)ymode;
                }
            }
            else
            {
                int m = modeBase;
                for (int y = 0; y < 4; ++y)
                {
                    int ymode = intraL[y];
                    for (int x = 0; x < 4; ++x)
                    {
                        int prob = (intraT[top + x] * 10 + ymode) * 9;
                        byte[] bp = BModesProba;
                        if (br.GetBit(bp[prob]) == 0)
                        {
                            ymode = 0;
                        }
                        else if (br.GetBit(bp[prob + 1]) == 0)
                        {
                            ymode = 1;
                        }
                        else if (br.GetBit(bp[prob + 2]) == 0)
                        {
                            ymode = 2;
                        }
                        else if (br.GetBit(bp[prob + 3]) == 0)
                        {
                            if (br.GetBit(bp[prob + 4]) == 0)
                            {
                                ymode = 3;
                            }
                            else
                            {
                                ymode = br.GetBit(bp[prob + 5]) == 0 ? 4 : 5;
                            }
                        }
                        else
                        {
                            if (br.GetBit(bp[prob + 6]) == 0)
                            {
                                ymode = 6;
                            }
                            else if (br.GetBit(bp[prob + 7]) == 0)
                            {
                                ymode = 7;
                            }
                            else
                            {
                                ymode = br.GetBit(bp[prob + 8]) == 0 ? 8 : 9;
                            }
                        }
                        intraT[top + x] = (byte)ymode;
                    }
                    imodes[m] = intraT[top];
                    imodes[m + 1] = intraT[top + 1];
                    imodes[m + 2] = intraT[top + 2];
                    imodes[m + 3] = intraT[top + 3];
                    m += 4;
                    intraL[y] = (byte)ymode;
                }
            }
            uvMode[mbX] = (byte)(br.GetBit(142) == 0 ? 0
                : br.GetBit(114) == 0 ? 2
                : br.GetBit(183) != 0 ? 1 : 3);
        }

        private int GetLargeValue(WebPBoolReader r, int p)
        {
            byte[] pr = proba;
            int v;
            if (r.GetBit(pr[p + 3]) == 0)
            {
                if (r.GetBit(pr[p + 4]) == 0)
                {
                    v = 2;
                }
                else
                {
                    v = 3 + r.GetBit(pr[p + 5]);
                }
            }
            else
            {
                if (r.GetBit(pr[p + 6]) == 0)
                {
                    if (r.GetBit(pr[p + 7]) == 0)
                    {
                        v = 5 + r.GetBit(159);
                    }
                    else
                    {
                        v = 7 + 2 * r.GetBit(165);
                        v += r.GetBit(145);
                    }
                }
                else
                {
                    int bit1 = r.GetBit(pr[p + 8]);
                    int bit0 = r.GetBit(pr[p + 9 + bit1]);
                    int cat = 2 * bit1 + bit0;
                    v = 0;
                    byte[] tab = Cat3456[cat];
                    for (int t = 0; tab[t] != 0; ++t)
                    {
                        v += v + r.GetBit(tab[t]);
                    }
                    v += 3 + (8 << cat);
                }
            }
            return v;
        }

        private int GetCoeffs(WebPBoolReader r, int type, int ctx, int dq0, int dq1, int n, short[] outArr, int outOff)
        {
            byte[] pr = proba;
            int bandBase = type * 17;
            int p = BandOffsets[bandBase + n] + ctx * 11;
            for (; n < 16; ++n)
            {
                if (r.GetBit(pr[p]) == 0)
                {
                    return n;
                }
                while (r.GetBit(pr[p + 1]) == 0)
                {
                    ++n;
                    p = BandOffsets[bandBase + n];
                    if (n == 16)
                    {
                        return 16;
                    }
                }
                int pCtx = BandOffsets[bandBase + n + 1];
                int v;
                if (r.GetBit(pr[p + 2]) == 0)
                {
                    v = 1;
                    p = pCtx + 11;
                }
                else
                {
                    v = GetLargeValue(r, p);
                    p = pCtx + 22;
                }
                outArr[outOff + Zigzag[n]] = (short)(r.GetSigned(v) * (n > 0 ? dq1 : dq0));
            }
            return 16;
        }

        private static uint NzCodeBits(uint nzCoeffs, int nzv, int dcNz)
        {
            nzCoeffs <<= 2;
            nzCoeffs |= (uint)((nzv > 3) ? 3 : (nzv > 1) ? 2 : dcNz);
            return nzCoeffs;
        }

        private bool ParseResiduals(int mbX, WebPBoolReader r)
        {
            int seg = segment[mbX] * 2;
            int dst = mbX * 384;
            short[] c = coeffs;
            int mbi = mbX + 1;
            Array.Clear(c, dst, 384);
            int first;
            int acType;
            if (!isI4x4[mbX])
            {
                short[] dc = dcTmp;
                Array.Clear(dc, 0, 16);
                int ctx = nzDc[mbi] + nzDc[0];
                int nzv = GetCoeffs(r, 1, ctx, y2Mat[seg], y2Mat[seg + 1], 0, dc, 0);
                byte flag = (byte)(nzv > 0 ? 1 : 0);
                nzDc[mbi] = flag;
                nzDc[0] = flag;
                if (nzv > 1)
                {
                    TransformWht(dc, c, dst);
                }
                else
                {
                    int dc0 = (dc[0] + 3) >> 3;
                    for (int i = 0; i < 16 * 16; i += 16)
                    {
                        c[dst + i] = (short)dc0;
                    }
                }
                first = 1;
                acType = 0;
            }
            else
            {
                first = 0;
                acType = 3;
            }

            int tnz = nz[mbi] & 0x0f;
            int lnz = nz[0] & 0x0f;
            uint nonZeroYv = 0;
            uint nonZeroUvv = 0;
            int y1Dq0 = y1Mat[seg];
            int y1Dq1 = y1Mat[seg + 1];
            for (int y = 0; y < 4; ++y)
            {
                int l = lnz & 1;
                uint nzCoeffs = 0;
                for (int x = 0; x < 4; ++x)
                {
                    int ctx = l + (tnz & 1);
                    int nzv = GetCoeffs(r, acType, ctx, y1Dq0, y1Dq1, first, c, dst);
                    l = nzv > first ? 1 : 0;
                    tnz = (tnz >> 1) | (l << 7);
                    nzCoeffs = NzCodeBits(nzCoeffs, nzv, c[dst] != 0 ? 1 : 0);
                    dst += 16;
                }
                tnz >>= 4;
                lnz = (lnz >> 1) | (l << 7);
                nonZeroYv = (nonZeroYv << 8) | nzCoeffs;
            }
            int outTnz = tnz;
            int outLnz = lnz >> 4;

            int uvDq0 = uvMat[seg];
            int uvDq1 = uvMat[seg + 1];
            for (int ch = 0; ch < 4; ch += 2)
            {
                uint nzCoeffs = 0;
                tnz = (nz[mbi] >> (4 + ch)) & 0xff;
                lnz = (nz[0] >> (4 + ch)) & 0xff;
                for (int y = 0; y < 2; ++y)
                {
                    int l = lnz & 1;
                    for (int x = 0; x < 2; ++x)
                    {
                        int ctx = l + (tnz & 1);
                        int nzv = GetCoeffs(r, 2, ctx, uvDq0, uvDq1, 0, c, dst);
                        l = nzv > 0 ? 1 : 0;
                        tnz = (tnz >> 1) | (l << 3);
                        nzCoeffs = NzCodeBits(nzCoeffs, nzv, c[dst] != 0 ? 1 : 0);
                        dst += 16;
                    }
                    tnz >>= 2;
                    lnz = (lnz >> 1) | (l << 5);
                }
                nonZeroUvv |= nzCoeffs << (4 * ch);
                outTnz |= (tnz << 4) << ch;
                outLnz |= (lnz & 0xf0) << ch;
            }
            nz[mbi] = (byte)outTnz;
            nz[0] = (byte)outLnz;
            nonZeroY[mbX] = nonZeroYv;
            nonZeroUv[mbX] = nonZeroUvv;
            return (nonZeroYv | nonZeroUvv) == 0;
        }

        private void DecodeMB(int mbX, WebPBoolReader tokenBr)
        {
            bool skip = useSkipProba && skipFlag[mbX];
            if (!skip)
            {
                skip = ParseResiduals(mbX, tokenBr);
            }
            else
            {
                nz[0] = 0;
                nz[mbX + 1] = 0;
                if (!isI4x4[mbX])
                {
                    nzDc[0] = 0;
                    nzDc[mbX + 1] = 0;
                }
                nonZeroY[mbX] = 0;
                nonZeroUv[mbX] = 0;
            }
            if (filterType > 0)
            {
                int idx = segment[mbX] * 2 + (isI4x4[mbX] ? 1 : 0);
                fLimit[mbX] = fsLimit[idx];
                fIlevel[mbX] = fsIlevel[idx];
                fHev[mbX] = fsHev[idx];
                fInner[mbX] = isI4x4[mbX] || !skip;
            }
        }

        private static int CheckMode(int mbX, int mbY, int mode)
        {
            if (mode == 0)
            {
                if (mbX == 0)
                {
                    return (mbY == 0) ? 6 : 5;
                }
                return (mbY == 0) ? 4 : 0;
            }
            return mode;
        }

        private void ReconstructRow(int mbY)
        {
            byte[] b = yuvB;
            for (int j = 0; j < 16; ++j)
            {
                b[YOff + j * Bps - 1] = 129;
            }
            for (int j = 0; j < 8; ++j)
            {
                b[UOff + j * Bps - 1] = 129;
                b[VOff + j * Bps - 1] = 129;
            }
            if (mbY > 0)
            {
                b[YOff - 1 - Bps] = 129;
                b[UOff - 1 - Bps] = 129;
                b[VOff - 1 - Bps] = 129;
            }
            else
            {
                for (int i = 0; i < 16 + 4 + 1; ++i)
                {
                    b[YOff - Bps - 1 + i] = 127;
                }
                for (int i = 0; i < 8 + 1; ++i)
                {
                    b[UOff - Bps - 1 + i] = 127;
                    b[VOff - Bps - 1 + i] = 127;
                }
            }
            for (int mbX = 0; mbX < mbW; ++mbX)
            {
                if (mbX > 0)
                {
                    for (int j = -1; j < 16; ++j)
                    {
                        Buffer.BlockCopy(b, YOff + j * Bps + 12, b, YOff + j * Bps - 4, 4);
                    }
                    for (int j = -1; j < 8; ++j)
                    {
                        Buffer.BlockCopy(b, UOff + j * Bps + 4, b, UOff + j * Bps - 4, 4);
                        Buffer.BlockCopy(b, VOff + j * Bps + 4, b, VOff + j * Bps - 4, 4);
                    }
                }
                int cb = mbX * 384;
                uint bits = nonZeroY[mbX];
                if (mbY > 0)
                {
                    Buffer.BlockCopy(topY, mbX * 16, b, YOff - Bps, 16);
                    Buffer.BlockCopy(topU, mbX * 8, b, UOff - Bps, 8);
                    Buffer.BlockCopy(topV, mbX * 8, b, VOff - Bps, 8);
                }
                if (isI4x4[mbX])
                {
                    int tr = YOff - Bps + 16;
                    if (mbY > 0)
                    {
                        if (mbX >= mbW - 1)
                        {
                            byte v = topY[mbX * 16 + 15];
                            b[tr] = v;
                            b[tr + 1] = v;
                            b[tr + 2] = v;
                            b[tr + 3] = v;
                        }
                        else
                        {
                            Buffer.BlockCopy(topY, (mbX + 1) * 16, b, tr, 4);
                        }
                    }
                    for (int k = 1; k <= 3; ++k)
                    {
                        Buffer.BlockCopy(b, tr, b, tr + k * 4 * Bps, 4);
                    }
                    int modeBase = mbX * 16;
                    for (int n = 0; n < 16; ++n, bits <<= 2)
                    {
                        int dst = YOff + Scan[n];
                        PredLuma4(imodes[modeBase + n], b, dst);
                        DoTransform(bits, cb + n * 16, b, dst);
                    }
                }
                else
                {
                    int predFunc = CheckMode(mbX, mbY, imodes[mbX * 16]);
                    PredLuma16(predFunc, b, YOff);
                    if (bits != 0)
                    {
                        for (int n = 0; n < 16; ++n, bits <<= 2)
                        {
                            DoTransform(bits, cb + n * 16, b, YOff + Scan[n]);
                        }
                    }
                }
                {
                    uint bitsUv = nonZeroUv[mbX];
                    int predFunc = CheckMode(mbX, mbY, uvMode[mbX]);
                    PredChroma8(predFunc, b, UOff);
                    PredChroma8(predFunc, b, VOff);
                    DoUvTransform(bitsUv, cb + 16 * 16, b, UOff);
                    DoUvTransform(bitsUv >> 8, cb + 20 * 16, b, VOff);
                }
                if (mbY < mbH - 1)
                {
                    Buffer.BlockCopy(b, YOff + 15 * Bps, topY, mbX * 16, 16);
                    Buffer.BlockCopy(b, UOff + 7 * Bps, topU, mbX * 8, 8);
                    Buffer.BlockCopy(b, VOff + 7 * Bps, topV, mbX * 8, 8);
                }
                int yOut = mbY * 16 * yStride + mbX * 16;
                int uvOut = mbY * 8 * uvStride + mbX * 8;
                for (int j = 0; j < 16; ++j)
                {
                    Buffer.BlockCopy(b, YOff + j * Bps, planeY, yOut + j * yStride, 16);
                }
                for (int j = 0; j < 8; ++j)
                {
                    Buffer.BlockCopy(b, UOff + j * Bps, planeU, uvOut + j * uvStride, 8);
                    Buffer.BlockCopy(b, VOff + j * Bps, planeV, uvOut + j * uvStride, 8);
                }
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static byte Clip8b(int v)
        {
            return (v & ~0xff) == 0 ? (byte)v : (v < 0) ? (byte)0 : (byte)255;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static int Mul1(int a)
        {
            return ((a * 20091) >> 16) + a;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static int Mul2(int a)
        {
            return (a * 35468) >> 16;
        }

        private void DoTransform(uint bits, int src, byte[] b, int dst)
        {
            switch (bits >> 30)
            {
                case 3:
                    TransformOne(src, b, dst);
                    break;
                case 2:
                    TransformAc3(src, b, dst);
                    break;
                case 1:
                    TransformDc(src, b, dst);
                    break;
                default:
                    break;
            }
        }

        private void DoUvTransform(uint bits, int src, byte[] b, int dst)
        {
            if ((bits & 0xff) != 0)
            {
                if ((bits & 0xaa) != 0)
                {
                    TransformOne(src, b, dst);
                    TransformOne(src + 16, b, dst + 4);
                    TransformOne(src + 32, b, dst + 4 * Bps);
                    TransformOne(src + 48, b, dst + 4 * Bps + 4);
                }
                else
                {
                    short[] c = coeffs;
                    if (c[src] != 0)
                    {
                        TransformDc(src, b, dst);
                    }
                    if (c[src + 16] != 0)
                    {
                        TransformDc(src + 16, b, dst + 4);
                    }
                    if (c[src + 32] != 0)
                    {
                        TransformDc(src + 32, b, dst + 4 * Bps);
                    }
                    if (c[src + 48] != 0)
                    {
                        TransformDc(src + 48, b, dst + 4 * Bps + 4);
                    }
                }
            }
        }

        private void TransformOne(int src, byte[] b, int dst)
        {
            short[] c = coeffs;
            int[] t = tmp;
            for (int i = 0; i < 4; ++i)
            {
                int i0 = c[src + i];
                int i4 = c[src + i + 4];
                int i8 = c[src + i + 8];
                int i12 = c[src + i + 12];
                int a = i0 + i8;
                int bb = i0 - i8;
                int cc = Mul2(i4) - Mul1(i12);
                int d = Mul1(i4) + Mul2(i12);
                t[i * 4 + 0] = a + d;
                t[i * 4 + 1] = bb + cc;
                t[i * 4 + 2] = bb - cc;
                t[i * 4 + 3] = a - d;
            }
            for (int i = 0; i < 4; ++i)
            {
                int dc = t[i] + 4;
                int a = dc + t[i + 8];
                int bb = dc - t[i + 8];
                int cc = Mul2(t[i + 4]) - Mul1(t[i + 12]);
                int d = Mul1(t[i + 4]) + Mul2(t[i + 12]);
                int o = dst + i * Bps;
                b[o] = Clip8b(b[o] + ((a + d) >> 3));
                b[o + 1] = Clip8b(b[o + 1] + ((bb + cc) >> 3));
                b[o + 2] = Clip8b(b[o + 2] + ((bb - cc) >> 3));
                b[o + 3] = Clip8b(b[o + 3] + ((a - d) >> 3));
            }
        }

        private void TransformAc3(int src, byte[] b, int dst)
        {
            short[] c = coeffs;
            int a = c[src] + 4;
            int c4 = Mul2(c[src + 4]);
            int d4 = Mul1(c[src + 4]);
            int c1 = Mul2(c[src + 1]);
            int d1 = Mul1(c[src + 1]);
            Store2(b, dst, a + d4, d1, c1);
            Store2(b, dst + Bps, a + c4, d1, c1);
            Store2(b, dst + 2 * Bps, a - c4, d1, c1);
            Store2(b, dst + 3 * Bps, a - d4, d1, c1);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void Store2(byte[] b, int o, int dc, int d, int c)
        {
            b[o] = Clip8b(b[o] + ((dc + d) >> 3));
            b[o + 1] = Clip8b(b[o + 1] + ((dc + c) >> 3));
            b[o + 2] = Clip8b(b[o + 2] + ((dc - c) >> 3));
            b[o + 3] = Clip8b(b[o + 3] + ((dc - d) >> 3));
        }

        private void TransformDc(int src, byte[] b, int dst)
        {
            int dcv = coeffs[src] + 4;
            int add = dcv >> 3;
            for (int j = 0; j < 4; ++j)
            {
                int o = dst + j * Bps;
                b[o] = Clip8b(b[o] + add);
                b[o + 1] = Clip8b(b[o + 1] + add);
                b[o + 2] = Clip8b(b[o + 2] + add);
                b[o + 3] = Clip8b(b[o + 3] + add);
            }
        }

        private void TransformWht(short[] input, short[] output, int outOff)
        {
            int[] t = tmp;
            for (int i = 0; i < 4; ++i)
            {
                int a0 = input[0 + i] + input[12 + i];
                int a1 = input[4 + i] + input[8 + i];
                int a2 = input[4 + i] - input[8 + i];
                int a3 = input[0 + i] - input[12 + i];
                t[0 + i] = a0 + a1;
                t[8 + i] = a0 - a1;
                t[4 + i] = a3 + a2;
                t[12 + i] = a3 - a2;
            }
            int o = outOff;
            for (int i = 0; i < 4; ++i)
            {
                int dc = t[0 + i * 4] + 3;
                int a0 = dc + t[3 + i * 4];
                int a1 = t[1 + i * 4] + t[2 + i * 4];
                int a2 = t[1 + i * 4] - t[2 + i * 4];
                int a3 = dc - t[3 + i * 4];
                output[o] = (short)((a0 + a1) >> 3);
                output[o + 16] = (short)((a3 + a2) >> 3);
                output[o + 32] = (short)((a0 - a1) >> 3);
                output[o + 48] = (short)((a3 - a2) >> 3);
                o += 64;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static byte Avg3(int a, int b, int c)
        {
            return (byte)((a + 2 * b + c + 2) >> 2);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static byte Avg2(int a, int b)
        {
            return (byte)((a + b + 1) >> 1);
        }

        private static void TrueMotion(byte[] b, int dst, int size)
        {
            int top = dst - Bps;
            int tl = b[top - 1];
            byte[] clip = Clip1;
            for (int y = 0; y < size; ++y)
            {
                int baseV = b[dst - 1] - tl + 255;
                for (int x = 0; x < size; ++x)
                {
                    b[dst + x] = clip[baseV + b[top + x]];
                }
                dst += Bps;
            }
        }

        private static void Fill(byte[] b, int dst, int size, byte v)
        {
            for (int j = 0; j < size; ++j)
            {
                int o = dst + j * Bps;
                for (int i = 0; i < size; ++i)
                {
                    b[o + i] = v;
                }
            }
        }

        private static void PredLuma16(int mode, byte[] b, int dst)
        {
            switch (mode)
            {
                case 0:
                {
                    int dc = 16;
                    for (int j = 0; j < 16; ++j)
                    {
                        dc += b[dst - 1 + j * Bps] + b[dst + j - Bps];
                    }
                    Fill(b, dst, 16, (byte)(dc >> 5));
                    break;
                }
                case 1:
                    TrueMotion(b, dst, 16);
                    break;
                case 2:
                    for (int j = 0; j < 16; ++j)
                    {
                        Buffer.BlockCopy(b, dst - Bps, b, dst + j * Bps, 16);
                    }
                    break;
                case 3:
                    for (int j = 0; j < 16; ++j)
                    {
                        int o = dst + j * Bps;
                        byte v = b[o - 1];
                        for (int i = 0; i < 16; ++i)
                        {
                            b[o + i] = v;
                        }
                    }
                    break;
                case 4:
                {
                    int dc = 8;
                    for (int j = 0; j < 16; ++j)
                    {
                        dc += b[dst - 1 + j * Bps];
                    }
                    Fill(b, dst, 16, (byte)(dc >> 4));
                    break;
                }
                case 5:
                {
                    int dc = 8;
                    for (int i = 0; i < 16; ++i)
                    {
                        dc += b[dst + i - Bps];
                    }
                    Fill(b, dst, 16, (byte)(dc >> 4));
                    break;
                }
                default:
                    Fill(b, dst, 16, 0x80);
                    break;
            }
        }

        private static void PredChroma8(int mode, byte[] b, int dst)
        {
            switch (mode)
            {
                case 0:
                {
                    int dc = 8;
                    for (int i = 0; i < 8; ++i)
                    {
                        dc += b[dst + i - Bps] + b[dst - 1 + i * Bps];
                    }
                    Fill(b, dst, 8, (byte)(dc >> 4));
                    break;
                }
                case 1:
                    TrueMotion(b, dst, 8);
                    break;
                case 2:
                    for (int j = 0; j < 8; ++j)
                    {
                        Buffer.BlockCopy(b, dst - Bps, b, dst + j * Bps, 8);
                    }
                    break;
                case 3:
                    for (int j = 0; j < 8; ++j)
                    {
                        int o = dst + j * Bps;
                        byte v = b[o - 1];
                        for (int i = 0; i < 8; ++i)
                        {
                            b[o + i] = v;
                        }
                    }
                    break;
                case 4:
                {
                    int dc = 4;
                    for (int i = 0; i < 8; ++i)
                    {
                        dc += b[dst - 1 + i * Bps];
                    }
                    Fill(b, dst, 8, (byte)(dc >> 3));
                    break;
                }
                case 5:
                {
                    int dc = 4;
                    for (int i = 0; i < 8; ++i)
                    {
                        dc += b[dst + i - Bps];
                    }
                    Fill(b, dst, 8, (byte)(dc >> 3));
                    break;
                }
                default:
                    Fill(b, dst, 8, 0x80);
                    break;
            }
        }

        private static void PredLuma4(int mode, byte[] b, int d)
        {
            const int S = Bps;
            switch (mode)
            {
                case 0:
                {
                    int dc = 4;
                    for (int i = 0; i < 4; ++i)
                    {
                        dc += b[d + i - S] + b[d - 1 + i * S];
                    }
                    Fill(b, d, 4, (byte)(dc >> 3));
                    break;
                }
                case 1:
                    TrueMotion(b, d, 4);
                    break;
                case 2:
                {
                    int t = d - S;
                    byte v0 = Avg3(b[t - 1], b[t], b[t + 1]);
                    byte v1 = Avg3(b[t], b[t + 1], b[t + 2]);
                    byte v2 = Avg3(b[t + 1], b[t + 2], b[t + 3]);
                    byte v3 = Avg3(b[t + 2], b[t + 3], b[t + 4]);
                    for (int i = 0; i < 4; ++i)
                    {
                        int o = d + i * S;
                        b[o] = v0;
                        b[o + 1] = v1;
                        b[o + 2] = v2;
                        b[o + 3] = v3;
                    }
                    break;
                }
                case 3:
                {
                    int A = b[d - 1 - S];
                    int B = b[d - 1];
                    int C = b[d - 1 + S];
                    int D = b[d - 1 + 2 * S];
                    int E = b[d - 1 + 3 * S];
                    FillRow4(b, d, Avg3(A, B, C));
                    FillRow4(b, d + S, Avg3(B, C, D));
                    FillRow4(b, d + 2 * S, Avg3(C, D, E));
                    FillRow4(b, d + 3 * S, Avg3(D, E, E));
                    break;
                }
                case 4:
                {
                    int I = b[d - 1];
                    int J = b[d - 1 + S];
                    int K = b[d - 1 + 2 * S];
                    int L = b[d - 1 + 3 * S];
                    int X = b[d - 1 - S];
                    int A = b[d - S];
                    int B = b[d + 1 - S];
                    int C = b[d + 2 - S];
                    int D = b[d + 3 - S];
                    b[d + 0 + 3 * S] = Avg3(J, K, L);
                    byte v = Avg3(I, J, K);
                    b[d + 1 + 3 * S] = v;
                    b[d + 0 + 2 * S] = v;
                    v = Avg3(X, I, J);
                    b[d + 2 + 3 * S] = v;
                    b[d + 1 + 2 * S] = v;
                    b[d + 0 + 1 * S] = v;
                    v = Avg3(A, X, I);
                    b[d + 3 + 3 * S] = v;
                    b[d + 2 + 2 * S] = v;
                    b[d + 1 + 1 * S] = v;
                    b[d + 0] = v;
                    v = Avg3(B, A, X);
                    b[d + 3 + 2 * S] = v;
                    b[d + 2 + 1 * S] = v;
                    b[d + 1] = v;
                    v = Avg3(C, B, A);
                    b[d + 3 + 1 * S] = v;
                    b[d + 2] = v;
                    b[d + 3] = Avg3(D, C, B);
                    break;
                }
                case 5:
                {
                    int I = b[d - 1];
                    int J = b[d - 1 + S];
                    int K = b[d - 1 + 2 * S];
                    int X = b[d - 1 - S];
                    int A = b[d - S];
                    int B = b[d + 1 - S];
                    int C = b[d + 2 - S];
                    int D = b[d + 3 - S];
                    byte v = Avg2(X, A);
                    b[d + 0] = v;
                    b[d + 1 + 2 * S] = v;
                    v = Avg2(A, B);
                    b[d + 1] = v;
                    b[d + 2 + 2 * S] = v;
                    v = Avg2(B, C);
                    b[d + 2] = v;
                    b[d + 3 + 2 * S] = v;
                    b[d + 3] = Avg2(C, D);
                    b[d + 0 + 3 * S] = Avg3(K, J, I);
                    b[d + 0 + 2 * S] = Avg3(J, I, X);
                    v = Avg3(I, X, A);
                    b[d + 0 + 1 * S] = v;
                    b[d + 1 + 3 * S] = v;
                    v = Avg3(X, A, B);
                    b[d + 1 + 1 * S] = v;
                    b[d + 2 + 3 * S] = v;
                    v = Avg3(A, B, C);
                    b[d + 2 + 1 * S] = v;
                    b[d + 3 + 3 * S] = v;
                    b[d + 3 + 1 * S] = Avg3(B, C, D);
                    break;
                }
                case 6:
                {
                    int t = d - S;
                    int A = b[t];
                    int B = b[t + 1];
                    int C = b[t + 2];
                    int D = b[t + 3];
                    int E = b[t + 4];
                    int F = b[t + 5];
                    int G = b[t + 6];
                    int H = b[t + 7];
                    b[d + 0] = Avg3(A, B, C);
                    byte v = Avg3(B, C, D);
                    b[d + 1] = v;
                    b[d + 0 + S] = v;
                    v = Avg3(C, D, E);
                    b[d + 2] = v;
                    b[d + 1 + S] = v;
                    b[d + 0 + 2 * S] = v;
                    v = Avg3(D, E, F);
                    b[d + 3] = v;
                    b[d + 2 + S] = v;
                    b[d + 1 + 2 * S] = v;
                    b[d + 0 + 3 * S] = v;
                    v = Avg3(E, F, G);
                    b[d + 3 + S] = v;
                    b[d + 2 + 2 * S] = v;
                    b[d + 1 + 3 * S] = v;
                    v = Avg3(F, G, H);
                    b[d + 3 + 2 * S] = v;
                    b[d + 2 + 3 * S] = v;
                    b[d + 3 + 3 * S] = Avg3(G, H, H);
                    break;
                }
                case 7:
                {
                    int t = d - S;
                    int A = b[t];
                    int B = b[t + 1];
                    int C = b[t + 2];
                    int D = b[t + 3];
                    int E = b[t + 4];
                    int F = b[t + 5];
                    int G = b[t + 6];
                    int H = b[t + 7];
                    b[d + 0] = Avg2(A, B);
                    byte v = Avg2(B, C);
                    b[d + 1] = v;
                    b[d + 0 + 2 * S] = v;
                    v = Avg2(C, D);
                    b[d + 2] = v;
                    b[d + 1 + 2 * S] = v;
                    v = Avg2(D, E);
                    b[d + 3] = v;
                    b[d + 2 + 2 * S] = v;
                    b[d + 0 + S] = Avg3(A, B, C);
                    v = Avg3(B, C, D);
                    b[d + 1 + S] = v;
                    b[d + 0 + 3 * S] = v;
                    v = Avg3(C, D, E);
                    b[d + 2 + S] = v;
                    b[d + 1 + 3 * S] = v;
                    v = Avg3(D, E, F);
                    b[d + 3 + S] = v;
                    b[d + 2 + 3 * S] = v;
                    b[d + 3 + 2 * S] = Avg3(E, F, G);
                    b[d + 3 + 3 * S] = Avg3(F, G, H);
                    break;
                }
                case 8:
                {
                    int I = b[d - 1];
                    int J = b[d - 1 + S];
                    int K = b[d - 1 + 2 * S];
                    int L = b[d - 1 + 3 * S];
                    int X = b[d - 1 - S];
                    int A = b[d - S];
                    int B = b[d + 1 - S];
                    int C = b[d + 2 - S];
                    byte v = Avg2(I, X);
                    b[d + 0] = v;
                    b[d + 2 + S] = v;
                    v = Avg2(J, I);
                    b[d + 0 + S] = v;
                    b[d + 2 + 2 * S] = v;
                    v = Avg2(K, J);
                    b[d + 0 + 2 * S] = v;
                    b[d + 2 + 3 * S] = v;
                    b[d + 0 + 3 * S] = Avg2(L, K);
                    b[d + 3] = Avg3(A, B, C);
                    b[d + 2] = Avg3(X, A, B);
                    v = Avg3(I, X, A);
                    b[d + 1] = v;
                    b[d + 3 + S] = v;
                    v = Avg3(J, I, X);
                    b[d + 1 + S] = v;
                    b[d + 3 + 2 * S] = v;
                    v = Avg3(K, J, I);
                    b[d + 1 + 2 * S] = v;
                    b[d + 3 + 3 * S] = v;
                    b[d + 1 + 3 * S] = Avg3(L, K, J);
                    break;
                }
                default:
                {
                    int I = b[d - 1];
                    int J = b[d - 1 + S];
                    int K = b[d - 1 + 2 * S];
                    int L = b[d - 1 + 3 * S];
                    b[d + 0] = Avg2(I, J);
                    byte v = Avg2(J, K);
                    b[d + 2] = v;
                    b[d + 0 + S] = v;
                    v = Avg2(K, L);
                    b[d + 2 + S] = v;
                    b[d + 0 + 2 * S] = v;
                    b[d + 1] = Avg3(I, J, K);
                    v = Avg3(J, K, L);
                    b[d + 3] = v;
                    b[d + 1 + S] = v;
                    v = Avg3(K, L, L);
                    b[d + 3 + S] = v;
                    b[d + 1 + 2 * S] = v;
                    byte lv = (byte)L;
                    b[d + 3 + 2 * S] = lv;
                    b[d + 2 + 2 * S] = lv;
                    b[d + 0 + 3 * S] = lv;
                    b[d + 1 + 3 * S] = lv;
                    b[d + 2 + 3 * S] = lv;
                    b[d + 3 + 3 * S] = lv;
                    break;
                }
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void FillRow4(byte[] b, int o, byte v)
        {
            b[o] = v;
            b[o + 1] = v;
            b[o + 2] = v;
            b[o + 3] = v;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static int Abs(int v)
        {
            return v < 0 ? -v : v;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void DoFilter2(byte[] p, int i, int step)
        {
            int p1 = p[i - 2 * step];
            int p0 = p[i - step];
            int q0 = p[i];
            int q1 = p[i + step];
            int a = 3 * (q0 - p0) + Sclip1[p1 - q1 + 1020];
            int a1 = Sclip2[((a + 4) >> 3) + 112];
            int a2 = Sclip2[((a + 3) >> 3) + 112];
            p[i - step] = Clip1[p0 + a2 + 255];
            p[i] = Clip1[q0 - a1 + 255];
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void DoFilter4(byte[] p, int i, int step)
        {
            int p1 = p[i - 2 * step];
            int p0 = p[i - step];
            int q0 = p[i];
            int q1 = p[i + step];
            int a = 3 * (q0 - p0);
            int a1 = Sclip2[((a + 4) >> 3) + 112];
            int a2 = Sclip2[((a + 3) >> 3) + 112];
            int a3 = (a1 + 1) >> 1;
            p[i - 2 * step] = Clip1[p1 + a3 + 255];
            p[i - step] = Clip1[p0 + a2 + 255];
            p[i] = Clip1[q0 - a1 + 255];
            p[i + step] = Clip1[q1 - a3 + 255];
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void DoFilter6(byte[] p, int i, int step)
        {
            int p2 = p[i - 3 * step];
            int p1 = p[i - 2 * step];
            int p0 = p[i - step];
            int q0 = p[i];
            int q1 = p[i + step];
            int q2 = p[i + 2 * step];
            int a = Sclip1[3 * (q0 - p0) + Sclip1[p1 - q1 + 1020] + 1020];
            int a1 = (27 * a + 63) >> 7;
            int a2 = (18 * a + 63) >> 7;
            int a3 = (9 * a + 63) >> 7;
            p[i - 3 * step] = Clip1[p2 + a3 + 255];
            p[i - 2 * step] = Clip1[p1 + a2 + 255];
            p[i - step] = Clip1[p0 + a1 + 255];
            p[i] = Clip1[q0 - a1 + 255];
            p[i + step] = Clip1[q1 - a2 + 255];
            p[i + 2 * step] = Clip1[q2 - a3 + 255];
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static bool Hev(byte[] p, int i, int step, int thresh)
        {
            int p1 = p[i - 2 * step];
            int p0 = p[i - step];
            int q0 = p[i];
            int q1 = p[i + step];
            return Abs(p1 - p0) > thresh || Abs(q1 - q0) > thresh;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static bool NeedsFilter(byte[] p, int i, int step, int t)
        {
            int p1 = p[i - 2 * step];
            int p0 = p[i - step];
            int q0 = p[i];
            int q1 = p[i + step];
            return (4 * Abs(p0 - q0) + Abs(p1 - q1)) <= t;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static bool NeedsFilter2(byte[] p, int i, int step, int t, int it)
        {
            int p3 = p[i - 4 * step];
            int p2 = p[i - 3 * step];
            int p1 = p[i - 2 * step];
            int p0 = p[i - step];
            int q0 = p[i];
            int q1 = p[i + step];
            int q2 = p[i + 2 * step];
            int q3 = p[i + 3 * step];
            if ((4 * Abs(p0 - q0) + Abs(p1 - q1)) > t)
            {
                return false;
            }
            return Abs(p3 - p2) <= it && Abs(p2 - p1) <= it && Abs(p1 - p0) <= it
                && Abs(q3 - q2) <= it && Abs(q2 - q1) <= it && Abs(q1 - q0) <= it;
        }

        private static void SimpleVFilter16(byte[] p, int i, int stride, int thresh)
        {
            int thresh2 = 2 * thresh + 1;
            for (int k = 0; k < 16; ++k)
            {
                if (NeedsFilter(p, i + k, stride, thresh2))
                {
                    DoFilter2(p, i + k, stride);
                }
            }
        }

        private static void SimpleHFilter16(byte[] p, int i, int stride, int thresh)
        {
            int thresh2 = 2 * thresh + 1;
            for (int k = 0; k < 16; ++k)
            {
                int o = i + k * stride;
                if (NeedsFilter(p, o, 1, thresh2))
                {
                    DoFilter2(p, o, 1);
                }
            }
        }

        private static void FilterLoop26(byte[] p, int i, int hstride, int vstride, int size, int thresh, int ithresh, int hevThresh)
        {
            int thresh2 = 2 * thresh + 1;
            while (size-- > 0)
            {
                if (NeedsFilter2(p, i, hstride, thresh2, ithresh))
                {
                    if (Hev(p, i, hstride, hevThresh))
                    {
                        DoFilter2(p, i, hstride);
                    }
                    else
                    {
                        DoFilter6(p, i, hstride);
                    }
                }
                i += vstride;
            }
        }

        private static void FilterLoop24(byte[] p, int i, int hstride, int vstride, int size, int thresh, int ithresh, int hevThresh)
        {
            int thresh2 = 2 * thresh + 1;
            while (size-- > 0)
            {
                if (NeedsFilter2(p, i, hstride, thresh2, ithresh))
                {
                    if (Hev(p, i, hstride, hevThresh))
                    {
                        DoFilter2(p, i, hstride);
                    }
                    else
                    {
                        DoFilter4(p, i, hstride);
                    }
                }
                i += vstride;
            }
        }

        private void DoFilter(int mbX, int mbY)
        {
            int limit = fLimit[mbX];
            if (limit == 0)
            {
                return;
            }
            int ilevel = fIlevel[mbX];
            bool inner = fInner[mbX];
            int ys = yStride;
            int yDst = mbY * 16 * ys + mbX * 16;
            byte[] py = planeY;
            if (filterType == 1)
            {
                if (mbX > 0)
                {
                    SimpleHFilter16(py, yDst, ys, limit + 4);
                }
                if (inner)
                {
                    for (int k = 1; k <= 3; ++k)
                    {
                        SimpleHFilter16(py, yDst + 4 * k, ys, limit);
                    }
                }
                if (mbY > 0)
                {
                    SimpleVFilter16(py, yDst, ys, limit + 4);
                }
                if (inner)
                {
                    for (int k = 1; k <= 3; ++k)
                    {
                        SimpleVFilter16(py, yDst + 4 * k * ys, ys, limit);
                    }
                }
            }
            else
            {
                int uvs = uvStride;
                int uvDst = mbY * 8 * uvs + mbX * 8;
                byte[] pu = planeU;
                byte[] pv = planeV;
                int hev = fHev[mbX];
                if (mbX > 0)
                {
                    FilterLoop26(py, yDst, 1, ys, 16, limit + 4, ilevel, hev);
                    FilterLoop26(pu, uvDst, 1, uvs, 8, limit + 4, ilevel, hev);
                    FilterLoop26(pv, uvDst, 1, uvs, 8, limit + 4, ilevel, hev);
                }
                if (inner)
                {
                    for (int k = 1; k <= 3; ++k)
                    {
                        FilterLoop24(py, yDst + 4 * k, 1, ys, 16, limit, ilevel, hev);
                    }
                    FilterLoop24(pu, uvDst + 4, 1, uvs, 8, limit, ilevel, hev);
                    FilterLoop24(pv, uvDst + 4, 1, uvs, 8, limit, ilevel, hev);
                }
                if (mbY > 0)
                {
                    FilterLoop26(py, yDst, ys, 1, 16, limit + 4, ilevel, hev);
                    FilterLoop26(pu, uvDst, uvs, 1, 8, limit + 4, ilevel, hev);
                    FilterLoop26(pv, uvDst, uvs, 1, 8, limit + 4, ilevel, hev);
                }
                if (inner)
                {
                    for (int k = 1; k <= 3; ++k)
                    {
                        FilterLoop24(py, yDst + 4 * k * ys, ys, 1, 16, limit, ilevel, hev);
                    }
                    FilterLoop24(pu, uvDst + 4 * uvs, uvs, 1, 8, limit, ilevel, hev);
                    FilterLoop24(pv, uvDst + 4 * uvs, uvs, 1, 8, limit, ilevel, hev);
                }
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static int MultHi(int v, int coeff)
        {
            return (v * coeff) >> 8;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static byte YuvClip8(int v)
        {
            return ((v & ~16383) == 0) ? (byte)(v >> 6) : (v < 0) ? (byte)0 : (byte)255;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void YuvToRgba(int y, int u, int v, byte[] dst, int o)
        {
            int yy = MultHi(y, 19077);
            dst[o] = YuvClip8(yy + MultHi(v, 26149) - 14234);
            dst[o + 1] = YuvClip8(yy - MultHi(u, 6419) - MultHi(v, 13320) + 8708);
            dst[o + 2] = YuvClip8(yy + MultHi(u, 33050) - 17685);
            dst[o + 3] = 0xff;
        }

        private static void UpsampleLinePair(byte[] yp, int topY, int botY, byte[] up, byte[] vp, int topUv, int curUv, byte[] dst, int topDst, int botDst, int len)
        {
            int lastPair = (len - 1) >> 1;
            uint tlUv = (uint)(up[topUv] | (vp[topUv] << 16));
            uint lUv = (uint)(up[curUv] | (vp[curUv] << 16));
            {
                uint uv0 = (3 * tlUv + lUv + 0x00020002u) >> 2;
                YuvToRgba(yp[topY], (int)(uv0 & 0xff), (int)((uv0 >> 16) & 0xff), dst, topDst);
            }
            if (botY >= 0)
            {
                uint uv0 = (3 * lUv + tlUv + 0x00020002u) >> 2;
                YuvToRgba(yp[botY], (int)(uv0 & 0xff), (int)((uv0 >> 16) & 0xff), dst, botDst);
            }
            for (int x = 1; x <= lastPair; ++x)
            {
                uint tUv = (uint)(up[topUv + x] | (vp[topUv + x] << 16));
                uint uv = (uint)(up[curUv + x] | (vp[curUv + x] << 16));
                uint avg = tlUv + tUv + lUv + uv + 0x00080008u;
                uint diag12 = (avg + 2 * (tUv + lUv)) >> 3;
                uint diag03 = (avg + 2 * (tlUv + uv)) >> 3;
                {
                    uint uv0 = (diag12 + tlUv) >> 1;
                    uint uv1 = (diag03 + tUv) >> 1;
                    YuvToRgba(yp[topY + 2 * x - 1], (int)(uv0 & 0xff), (int)((uv0 >> 16) & 0xff), dst, topDst + (2 * x - 1) * 4);
                    YuvToRgba(yp[topY + 2 * x], (int)(uv1 & 0xff), (int)((uv1 >> 16) & 0xff), dst, topDst + (2 * x) * 4);
                }
                if (botY >= 0)
                {
                    uint uv0 = (diag03 + lUv) >> 1;
                    uint uv1 = (diag12 + uv) >> 1;
                    YuvToRgba(yp[botY + 2 * x - 1], (int)(uv0 & 0xff), (int)((uv0 >> 16) & 0xff), dst, botDst + (2 * x - 1) * 4);
                    YuvToRgba(yp[botY + 2 * x], (int)(uv1 & 0xff), (int)((uv1 >> 16) & 0xff), dst, botDst + (2 * x) * 4);
                }
                tlUv = tUv;
                lUv = uv;
            }
            if ((len & 1) == 0)
            {
                {
                    uint uv0 = (3 * tlUv + lUv + 0x00020002u) >> 2;
                    YuvToRgba(yp[topY + len - 1], (int)(uv0 & 0xff), (int)((uv0 >> 16) & 0xff), dst, topDst + (len - 1) * 4);
                }
                if (botY >= 0)
                {
                    uint uv0 = (3 * lUv + tlUv + 0x00020002u) >> 2;
                    YuvToRgba(yp[botY + len - 1], (int)(uv0 & 0xff), (int)((uv0 >> 16) & 0xff), dst, botDst + (len - 1) * 4);
                }
            }
        }

        private void EmitRgba(byte[] rgba, byte[] alpha)
        {
            int w = width;
            int h = height;
            int ys = yStride;
            int uvs = uvStride;
            int rowBytes = w * 4;
            UpsampleLinePair(planeY, 0, -1, planeU, planeV, 0, 0, rgba, 0, -1, w);
            int y = 0;
            for (; y + 2 < h; y += 2)
            {
                int uvRow = y >> 1;
                UpsampleLinePair(planeY, (y + 1) * ys, (y + 2) * ys, planeU, planeV, uvRow * uvs, (uvRow + 1) * uvs,
                    rgba, (y + 1) * rowBytes, (y + 2) * rowBytes, w);
            }
            if ((h & 1) == 0)
            {
                int cur = ((h >> 1) - 1) * uvs;
                UpsampleLinePair(planeY, (h - 1) * ys, -1, planeU, planeV, cur, cur, rgba, (h - 1) * rowBytes, -1, w);
            }
            if (alpha != null)
            {
                int n = w * h;
                for (int i = 0; i < n; ++i)
                {
                    rgba[i * 4 + 3] = alpha[i];
                }
            }
        }

        private static byte[] BuildLog2Floor()
        {
            byte[] t = new byte[256];
            for (int i = 1; i < 256; ++i)
            {
                int v = i;
                int r = 0;
                while (v > 1)
                {
                    v >>= 1;
                    ++r;
                }
                t[i] = (byte)r;
            }
            return t;
        }

        private static sbyte[] BuildSclip(int range, int lo, int hi)
        {
            sbyte[] t = new sbyte[range * 2 + 1];
            for (int i = -range; i <= range; ++i)
            {
                t[i + range] = (sbyte)(i < lo ? lo : i > hi ? hi : i);
            }
            return t;
        }

        private static byte[] BuildClip1()
        {
            byte[] t = new byte[255 + 511 + 1];
            for (int i = -255; i <= 511; ++i)
            {
                t[i + 255] = (byte)(i < 0 ? 0 : i > 255 ? 255 : i);
            }
            return t;
        }

        private static int[] BuildBandOffsets()
        {
            int[] t = new int[4 * 17];
            byte[] bands = { 0, 1, 2, 3, 6, 4, 5, 6, 6, 6, 6, 6, 6, 6, 6, 7, 0 };
            for (int type = 0; type < 4; ++type)
            {
                for (int n = 0; n < 17; ++n)
                {
                    t[type * 17 + n] = (type * 8 + bands[n]) * 33;
                }
            }
            return t;
        }

        private static readonly byte[] CoeffsProba0 =
        {
            128, 128, 128, 128, 128, 128, 128, 128, 128, 128, 128, 128, 128, 128, 128, 128, 128, 128, 128, 128,
            128, 128, 128, 128, 128, 128, 128, 128, 128, 128, 128, 128, 128, 253, 136, 254, 255, 228, 219, 128,
            128, 128, 128, 128, 189, 129, 242, 255, 227, 213, 255, 219, 128, 128, 128, 106, 126, 227, 252, 214,
            209, 255, 255, 128, 128, 128, 1, 98, 248, 255, 236, 226, 255, 255, 128, 128, 128, 181, 133, 238,
            254, 221, 234, 255, 154, 128, 128, 128, 78, 134, 202, 247, 198, 180, 255, 219, 128, 128, 128, 1,
            185, 249, 255, 243, 255, 128, 128, 128, 128, 128, 184, 150, 247, 255, 236, 224, 128, 128, 128, 128,
            128, 77, 110, 216, 255, 236, 230, 128, 128, 128, 128, 128, 1, 101, 251, 255, 241, 255, 128, 128,
            128, 128, 128, 170, 139, 241, 252, 236, 209, 255, 255, 128, 128, 128, 37, 116, 196, 243, 228, 255,
            255, 255, 128, 128, 128, 1, 204, 254, 255, 245, 255, 128, 128, 128, 128, 128, 207, 160, 250, 255,
            238, 128, 128, 128, 128, 128, 128, 102, 103, 231, 255, 211, 171, 128, 128, 128, 128, 128, 1, 152,
            252, 255, 240, 255, 128, 128, 128, 128, 128, 177, 135, 243, 255, 234, 225, 128, 128, 128, 128, 128,
            80, 129, 211, 255, 194, 224, 128, 128, 128, 128, 128, 1, 1, 255, 128, 128, 128, 128, 128, 128,
            128, 128, 246, 1, 255, 128, 128, 128, 128, 128, 128, 128, 128, 255, 128, 128, 128, 128, 128, 128,
            128, 128, 128, 128, 198, 35, 237, 223, 193, 187, 162, 160, 145, 155, 62, 131, 45, 198, 221, 172,
            176, 220, 157, 252, 221, 1, 68, 47, 146, 208, 149, 167, 221, 162, 255, 223, 128, 1, 149, 241,
            255, 221, 224, 255, 255, 128, 128, 128, 184, 141, 234, 253, 222, 220, 255, 199, 128, 128, 128, 81,
            99, 181, 242, 176, 190, 249, 202, 255, 255, 128, 1, 129, 232, 253, 214, 197, 242, 196, 255, 255,
            128, 99, 121, 210, 250, 201, 198, 255, 202, 128, 128, 128, 23, 91, 163, 242, 170, 187, 247, 210,
            255, 255, 128, 1, 200, 246, 255, 234, 255, 128, 128, 128, 128, 128, 109, 178, 241, 255, 231, 245,
            255, 255, 128, 128, 128, 44, 130, 201, 253, 205, 192, 255, 255, 128, 128, 128, 1, 132, 239, 251,
            219, 209, 255, 165, 128, 128, 128, 94, 136, 225, 251, 218, 190, 255, 255, 128, 128, 128, 22, 100,
            174, 245, 186, 161, 255, 199, 128, 128, 128, 1, 182, 249, 255, 232, 235, 128, 128, 128, 128, 128,
            124, 143, 241, 255, 227, 234, 128, 128, 128, 128, 128, 35, 77, 181, 251, 193, 211, 255, 205, 128,
            128, 128, 1, 157, 247, 255, 236, 231, 255, 255, 128, 128, 128, 121, 141, 235, 255, 225, 227, 255,
            255, 128, 128, 128, 45, 99, 188, 251, 195, 217, 255, 224, 128, 128, 128, 1, 1, 251, 255, 213,
            255, 128, 128, 128, 128, 128, 203, 1, 248, 255, 255, 128, 128, 128, 128, 128, 128, 137, 1, 177,
            255, 224, 255, 128, 128, 128, 128, 128, 253, 9, 248, 251, 207, 208, 255, 192, 128, 128, 128, 175,
            13, 224, 243, 193, 185, 249, 198, 255, 255, 128, 73, 17, 171, 221, 161, 179, 236, 167, 255, 234,
            128, 1, 95, 247, 253, 212, 183, 255, 255, 128, 128, 128, 239, 90, 244, 250, 211, 209, 255, 255,
            128, 128, 128, 155, 77, 195, 248, 188, 195, 255, 255, 128, 128, 128, 1, 24, 239, 251, 218, 219,
            255, 205, 128, 128, 128, 201, 51, 219, 255, 196, 186, 128, 128, 128, 128, 128, 69, 46, 190, 239,
            201, 218, 255, 228, 128, 128, 128, 1, 191, 251, 255, 255, 128, 128, 128, 128, 128, 128, 223, 165,
            249, 255, 213, 255, 128, 128, 128, 128, 128, 141, 124, 248, 255, 255, 128, 128, 128, 128, 128, 128,
            1, 16, 248, 255, 255, 128, 128, 128, 128, 128, 128, 190, 36, 230, 255, 236, 255, 128, 128, 128,
            128, 128, 149, 1, 255, 128, 128, 128, 128, 128, 128, 128, 128, 1, 226, 255, 128, 128, 128, 128,
            128, 128, 128, 128, 247, 192, 255, 128, 128, 128, 128, 128, 128, 128, 128, 240, 128, 255, 128, 128,
            128, 128, 128, 128, 128, 128, 1, 134, 252, 255, 255, 128, 128, 128, 128, 128, 128, 213, 62, 250,
            255, 255, 128, 128, 128, 128, 128, 128, 55, 93, 255, 128, 128, 128, 128, 128, 128, 128, 128, 128,
            128, 128, 128, 128, 128, 128, 128, 128, 128, 128, 128, 128, 128, 128, 128, 128, 128, 128, 128, 128,
            128, 128, 128, 128, 128, 128, 128, 128, 128, 128, 128, 128, 202, 24, 213, 235, 186, 191, 220, 160,
            240, 175, 255, 126, 38, 182, 232, 169, 184, 228, 174, 255, 187, 128, 61, 46, 138, 219, 151, 178,
            240, 170, 255, 216, 128, 1, 112, 230, 250, 199, 191, 247, 159, 255, 255, 128, 166, 109, 228, 252,
            211, 215, 255, 174, 128, 128, 128, 39, 77, 162, 232, 172, 180, 245, 178, 255, 255, 128, 1, 52,
            220, 246, 198, 199, 249, 220, 255, 255, 128, 124, 74, 191, 243, 183, 193, 250, 221, 255, 255, 128,
            24, 71, 130, 219, 154, 170, 243, 182, 255, 255, 128, 1, 182, 225, 249, 219, 240, 255, 224, 128,
            128, 128, 149, 150, 226, 252, 216, 205, 255, 171, 128, 128, 128, 28, 108, 170, 242, 183, 194, 254,
            223, 255, 255, 128, 1, 81, 230, 252, 204, 203, 255, 192, 128, 128, 128, 123, 102, 209, 247, 188,
            196, 255, 233, 128, 128, 128, 20, 95, 153, 243, 164, 173, 255, 203, 128, 128, 128, 1, 222, 248,
            255, 216, 213, 128, 128, 128, 128, 128, 168, 175, 246, 252, 235, 205, 255, 255, 128, 128, 128, 47,
            116, 215, 255, 211, 212, 255, 255, 128, 128, 128, 1, 121, 236, 253, 212, 214, 255, 255, 128, 128,
            128, 141, 84, 213, 252, 201, 202, 255, 219, 128, 128, 128, 42, 80, 160, 240, 162, 185, 255, 205,
            128, 128, 128, 1, 1, 255, 128, 128, 128, 128, 128, 128, 128, 128, 244, 1, 255, 128, 128, 128,
            128, 128, 128, 128, 128, 238, 1, 255, 128, 128, 128, 128, 128, 128, 128, 128,
        };
        private static readonly byte[] CoeffsUpdateProba =
        {
            255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255,
            255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 176, 246, 255, 255, 255, 255, 255,
            255, 255, 255, 255, 223, 241, 252, 255, 255, 255, 255, 255, 255, 255, 255, 249, 253, 253, 255, 255,
            255, 255, 255, 255, 255, 255, 255, 244, 252, 255, 255, 255, 255, 255, 255, 255, 255, 234, 254, 254,
            255, 255, 255, 255, 255, 255, 255, 255, 253, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255,
            246, 254, 255, 255, 255, 255, 255, 255, 255, 255, 239, 253, 254, 255, 255, 255, 255, 255, 255, 255,
            255, 254, 255, 254, 255, 255, 255, 255, 255, 255, 255, 255, 255, 248, 254, 255, 255, 255, 255, 255,
            255, 255, 255, 251, 255, 254, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255,
            255, 255, 255, 255, 255, 255, 253, 254, 255, 255, 255, 255, 255, 255, 255, 255, 251, 254, 254, 255,
            255, 255, 255, 255, 255, 255, 255, 254, 255, 254, 255, 255, 255, 255, 255, 255, 255, 255, 255, 254,
            253, 255, 254, 255, 255, 255, 255, 255, 255, 250, 255, 254, 255, 254, 255, 255, 255, 255, 255, 255,
            254, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255,
            255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255,
            255, 255, 255, 255, 217, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 225, 252, 241, 253, 255,
            255, 254, 255, 255, 255, 255, 234, 250, 241, 250, 253, 255, 253, 254, 255, 255, 255, 255, 254, 255,
            255, 255, 255, 255, 255, 255, 255, 255, 223, 254, 254, 255, 255, 255, 255, 255, 255, 255, 255, 238,
            253, 254, 254, 255, 255, 255, 255, 255, 255, 255, 255, 248, 254, 255, 255, 255, 255, 255, 255, 255,
            255, 249, 254, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255,
            255, 255, 255, 255, 253, 255, 255, 255, 255, 255, 255, 255, 255, 255, 247, 254, 255, 255, 255, 255,
            255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 253, 254, 255,
            255, 255, 255, 255, 255, 255, 255, 252, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255,
            255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 254, 254, 255, 255, 255, 255, 255, 255, 255, 255,
            253, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255,
            255, 255, 255, 254, 253, 255, 255, 255, 255, 255, 255, 255, 255, 250, 255, 255, 255, 255, 255, 255,
            255, 255, 255, 255, 254, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255,
            255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255,
            255, 255, 255, 255, 255, 255, 255, 255, 186, 251, 250, 255, 255, 255, 255, 255, 255, 255, 255, 234,
            251, 244, 254, 255, 255, 255, 255, 255, 255, 255, 251, 251, 243, 253, 254, 255, 254, 255, 255, 255,
            255, 255, 253, 254, 255, 255, 255, 255, 255, 255, 255, 255, 236, 253, 254, 255, 255, 255, 255, 255,
            255, 255, 255, 251, 253, 253, 254, 254, 255, 255, 255, 255, 255, 255, 255, 254, 254, 255, 255, 255,
            255, 255, 255, 255, 255, 254, 254, 254, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255,
            255, 255, 255, 255, 255, 255, 255, 255, 254, 255, 255, 255, 255, 255, 255, 255, 255, 255, 254, 254,
            255, 255, 255, 255, 255, 255, 255, 255, 255, 254, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255,
            255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 254, 255, 255, 255, 255, 255, 255, 255, 255,
            255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255,
            255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255,
            255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255,
            255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255,
            255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255,
            255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 248, 255, 255, 255, 255, 255, 255, 255,
            255, 255, 255, 250, 254, 252, 254, 255, 255, 255, 255, 255, 255, 255, 248, 254, 249, 253, 255, 255,
            255, 255, 255, 255, 255, 255, 253, 253, 255, 255, 255, 255, 255, 255, 255, 255, 246, 253, 253, 255,
            255, 255, 255, 255, 255, 255, 255, 252, 254, 251, 254, 254, 255, 255, 255, 255, 255, 255, 255, 254,
            252, 255, 255, 255, 255, 255, 255, 255, 255, 248, 254, 253, 255, 255, 255, 255, 255, 255, 255, 255,
            253, 255, 254, 254, 255, 255, 255, 255, 255, 255, 255, 255, 251, 254, 255, 255, 255, 255, 255, 255,
            255, 255, 245, 251, 254, 255, 255, 255, 255, 255, 255, 255, 255, 253, 253, 254, 255, 255, 255, 255,
            255, 255, 255, 255, 255, 251, 253, 255, 255, 255, 255, 255, 255, 255, 255, 252, 253, 254, 255, 255,
            255, 255, 255, 255, 255, 255, 255, 254, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 252, 255,
            255, 255, 255, 255, 255, 255, 255, 255, 249, 255, 254, 255, 255, 255, 255, 255, 255, 255, 255, 255,
            255, 254, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 253, 255, 255, 255, 255, 255, 255, 255,
            255, 250, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255,
            255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 254, 255, 255, 255, 255, 255,
            255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255,
        };
        private static readonly byte[] BModesProba =
        {
            231, 120, 48, 89, 115, 113, 120, 152, 112, 152, 179, 64, 126, 170, 118, 46, 70, 95, 175, 69,
            143, 80, 85, 82, 72, 155, 103, 56, 58, 10, 171, 218, 189, 17, 13, 152, 114, 26, 17, 163,
            44, 195, 21, 10, 173, 121, 24, 80, 195, 26, 62, 44, 64, 85, 144, 71, 10, 38, 171, 213,
            144, 34, 26, 170, 46, 55, 19, 136, 160, 33, 206, 71, 63, 20, 8, 114, 114, 208, 12, 9,
            226, 81, 40, 11, 96, 182, 84, 29, 16, 36, 134, 183, 89, 137, 98, 101, 106, 165, 148, 72,
            187, 100, 130, 157, 111, 32, 75, 80, 66, 102, 167, 99, 74, 62, 40, 234, 128, 41, 53, 9,
            178, 241, 141, 26, 8, 107, 74, 43, 26, 146, 73, 166, 49, 23, 157, 65, 38, 105, 160, 51,
            52, 31, 115, 128, 104, 79, 12, 27, 217, 255, 87, 17, 7, 87, 68, 71, 44, 114, 51, 15,
            186, 23, 47, 41, 14, 110, 182, 183, 21, 17, 194, 66, 45, 25, 102, 197, 189, 23, 18, 22,
            88, 88, 147, 150, 42, 46, 45, 196, 205, 43, 97, 183, 117, 85, 38, 35, 179, 61, 39, 53,
            200, 87, 26, 21, 43, 232, 171, 56, 34, 51, 104, 114, 102, 29, 93, 77, 39, 28, 85, 171,
            58, 165, 90, 98, 64, 34, 22, 116, 206, 23, 34, 43, 166, 73, 107, 54, 32, 26, 51, 1,
            81, 43, 31, 68, 25, 106, 22, 64, 171, 36, 225, 114, 34, 19, 21, 102, 132, 188, 16, 76,
            124, 62, 18, 78, 95, 85, 57, 50, 48, 51, 193, 101, 35, 159, 215, 111, 89, 46, 111, 60,
            148, 31, 172, 219, 228, 21, 18, 111, 112, 113, 77, 85, 179, 255, 38, 120, 114, 40, 42, 1,
            196, 245, 209, 10, 25, 109, 88, 43, 29, 140, 166, 213, 37, 43, 154, 61, 63, 30, 155, 67,
            45, 68, 1, 209, 100, 80, 8, 43, 154, 1, 51, 26, 71, 142, 78, 78, 16, 255, 128, 34,
            197, 171, 41, 40, 5, 102, 211, 183, 4, 1, 221, 51, 50, 17, 168, 209, 192, 23, 25, 82,
            138, 31, 36, 171, 27, 166, 38, 44, 229, 67, 87, 58, 169, 82, 115, 26, 59, 179, 63, 59,
            90, 180, 59, 166, 93, 73, 154, 40, 40, 21, 116, 143, 209, 34, 39, 175, 47, 15, 16, 183,
            34, 223, 49, 45, 183, 46, 17, 33, 183, 6, 98, 15, 32, 183, 57, 46, 22, 24, 128, 1,
            54, 17, 37, 65, 32, 73, 115, 28, 128, 23, 128, 205, 40, 3, 9, 115, 51, 192, 18, 6,
            223, 87, 37, 9, 115, 59, 77, 64, 21, 47, 104, 55, 44, 218, 9, 54, 53, 130, 226, 64,
            90, 70, 205, 40, 41, 23, 26, 57, 54, 57, 112, 184, 5, 41, 38, 166, 213, 30, 34, 26,
            133, 152, 116, 10, 32, 134, 39, 19, 53, 221, 26, 114, 32, 73, 255, 31, 9, 65, 234, 2,
            15, 1, 118, 73, 75, 32, 12, 51, 192, 255, 160, 43, 51, 88, 31, 35, 67, 102, 85, 55,
            186, 85, 56, 21, 23, 111, 59, 205, 45, 37, 192, 55, 38, 70, 124, 73, 102, 1, 34, 98,
            125, 98, 42, 88, 104, 85, 117, 175, 82, 95, 84, 53, 89, 128, 100, 113, 101, 45, 75, 79,
            123, 47, 51, 128, 81, 171, 1, 57, 17, 5, 71, 102, 57, 53, 41, 49, 38, 33, 13, 121,
            57, 73, 26, 1, 85, 41, 10, 67, 138, 77, 110, 90, 47, 114, 115, 21, 2, 10, 102, 255,
            166, 23, 6, 101, 29, 16, 10, 85, 128, 101, 196, 26, 57, 18, 10, 102, 102, 213, 34, 20,
            43, 117, 20, 15, 36, 163, 128, 68, 1, 26, 102, 61, 71, 37, 34, 53, 31, 243, 192, 69,
            60, 71, 38, 73, 119, 28, 222, 37, 68, 45, 128, 34, 1, 47, 11, 245, 171, 62, 17, 19,
            70, 146, 85, 55, 62, 70, 37, 43, 37, 154, 100, 163, 85, 160, 1, 63, 9, 92, 136, 28,
            64, 32, 201, 85, 75, 15, 9, 9, 64, 255, 184, 119, 16, 86, 6, 28, 5, 64, 255, 25,
            248, 1, 56, 8, 17, 132, 137, 255, 55, 116, 128, 58, 15, 20, 82, 135, 57, 26, 121, 40,
            164, 50, 31, 137, 154, 133, 25, 35, 218, 51, 103, 44, 131, 131, 123, 31, 6, 158, 86, 40,
            64, 135, 148, 224, 45, 183, 128, 22, 26, 17, 131, 240, 154, 14, 1, 209, 45, 16, 21, 91,
            64, 222, 7, 1, 197, 56, 21, 39, 155, 60, 138, 23, 102, 213, 83, 12, 13, 54, 192, 255,
            68, 47, 28, 85, 26, 85, 85, 128, 128, 32, 146, 171, 18, 11, 7, 63, 144, 171, 4, 4,
            246, 35, 27, 10, 146, 174, 171, 12, 26, 128, 190, 80, 35, 99, 180, 80, 126, 54, 45, 85,
            126, 47, 87, 176, 51, 41, 20, 32, 101, 75, 128, 139, 118, 146, 116, 128, 85, 56, 41, 15,
            176, 236, 85, 37, 9, 62, 71, 30, 17, 119, 118, 255, 17, 18, 138, 101, 38, 60, 138, 55,
            70, 43, 26, 142, 146, 36, 19, 30, 171, 255, 97, 27, 20, 138, 45, 61, 62, 219, 1, 81,
            188, 64, 32, 41, 20, 117, 151, 142, 20, 21, 163, 112, 19, 12, 61, 195, 128, 48, 4, 24,
        };
        private static readonly byte[] DcTable =
        {
            4, 5, 6, 7, 8, 9, 10, 10, 11, 12, 13, 14, 15, 16, 17, 17, 18, 19, 20, 20,
            21, 21, 22, 22, 23, 23, 24, 25, 25, 26, 27, 28, 29, 30, 31, 32, 33, 34, 35, 36,
            37, 37, 38, 39, 40, 41, 42, 43, 44, 45, 46, 46, 47, 48, 49, 50, 51, 52, 53, 54,
            55, 56, 57, 58, 59, 60, 61, 62, 63, 64, 65, 66, 67, 68, 69, 70, 71, 72, 73, 74,
            75, 76, 76, 77, 78, 79, 80, 81, 82, 83, 84, 85, 86, 87, 88, 89, 91, 93, 95, 96,
            98, 100, 101, 102, 104, 106, 108, 110, 112, 114, 116, 118, 122, 124, 126, 128, 130, 132, 134, 136,
            138, 140, 143, 145, 148, 151, 154, 157,
        };
        private static readonly ushort[] AcTable =
        {
            4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21, 22, 23,
            24, 25, 26, 27, 28, 29, 30, 31, 32, 33, 34, 35, 36, 37, 38, 39, 40, 41, 42, 43,
            44, 45, 46, 47, 48, 49, 50, 51, 52, 53, 54, 55, 56, 57, 58, 60, 62, 64, 66, 68,
            70, 72, 74, 76, 78, 80, 82, 84, 86, 88, 90, 92, 94, 96, 98, 100, 102, 104, 106, 108,
            110, 112, 114, 116, 119, 122, 125, 128, 131, 134, 137, 140, 143, 146, 149, 152, 155, 158, 161, 164,
            167, 170, 173, 177, 181, 185, 189, 193, 197, 201, 205, 209, 213, 217, 221, 225, 229, 234, 239, 245,
            249, 254, 259, 264, 269, 274, 279, 284,
        };
    }

    internal static class WebPAlphaDecoder
    {
        public static bool Decode(byte[] data, int offset, int length, int width, int height, byte[] alpha, out string error)
        {
            error = null;
            if (length <= 1)
            {
                error = "empty alpha chunk";
                return false;
            }
            int hdr = data[offset];
            int method = hdr & 0x03;
            int filter = (hdr >> 2) & 0x03;
            int preProcessing = (hdr >> 4) & 0x03;
            int reserved = (hdr >> 6) & 0x03;
            if (method > 1 || preProcessing > 1 || reserved != 0)
            {
                error = "invalid alpha header";
                return false;
            }
            int src = offset + 1;
            int srcLen = length - 1;
            if (method == 0)
            {
                if ((long)srcLen < (long)width * height)
                {
                    error = "truncated raw alpha data";
                    return false;
                }
                int prev = -1;
                for (int y = 0; y < height; ++y)
                {
                    int row = y * width;
                    Unfilter(filter, alpha, prev, data, src + row, alpha, row, width);
                    prev = row;
                }
                return true;
            }
            if (!WebPLosslessDecoder.DecodeAlpha(data, src, srcLen, width, height, alpha, out error))
            {
                return false;
            }
            if (filter != 0)
            {
                int prev = -1;
                for (int y = 0; y < height; ++y)
                {
                    int row = y * width;
                    Unfilter(filter, alpha, prev, alpha, row, alpha, row, width);
                    prev = row;
                }
            }
            return true;
        }

        private static void Unfilter(int filter, byte[] prevArr, int prev, byte[] input, int inOff, byte[] output, int outOff, int width)
        {
            if (filter == 0)
            {
                if (input != output || inOff != outOff)
                {
                    Buffer.BlockCopy(input, inOff, output, outOff, width);
                }
                return;
            }
            if (filter == 1 || prev < 0)
            {
                int pred = (filter == 1 && prev >= 0) ? prevArr[prev] : 0;
                for (int i = 0; i < width; ++i)
                {
                    pred = (byte)(pred + input[inOff + i]);
                    output[outOff + i] = (byte)pred;
                }
                return;
            }
            if (filter == 2)
            {
                for (int i = 0; i < width; ++i)
                {
                    output[outOff + i] = (byte)(prevArr[prev + i] + input[inOff + i]);
                }
                return;
            }
            int top = prevArr[prev];
            int topLeft = top;
            int left = top;
            for (int i = 0; i < width; ++i)
            {
                top = prevArr[prev + i];
                int g = left + top - topLeft;
                int pred = ((g & ~0xff) == 0) ? g : (g < 0) ? 0 : 255;
                left = (byte)(input[inOff + i] + pred);
                topLeft = top;
                output[outOff + i] = (byte)left;
            }
        }
    }

    internal sealed class WebPLosslessDecoder
    {
        private const int NumLiteralCodes = 256;
        private const int NumLengthCodes = 24;
        private const int NumDistanceCodes = 40;
        private const int HuffmanTableBits = 8;
        private const int HuffmanTableMask = (1 << HuffmanTableBits) - 1;
        private const int LengthsTableBits = 7;
        private const int MaxAllowedCodeLength = 15;
        private const int MaxHuffmanEntries = 1 << 24;
        private const uint ArgbBlack = 0xff000000u;

        private static readonly ushort[] AlphabetSize = { NumLiteralCodes + NumLengthCodes, NumLiteralCodes, NumLiteralCodes, NumLiteralCodes, NumDistanceCodes };
        private static readonly byte[] LiteralMap = { 0, 1, 1, 1, 0 };
        private static readonly byte[] CodeLengthCodeOrder = { 17, 18, 0, 1, 2, 3, 4, 5, 16, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15 };
        private static readonly byte[] CodeLengthExtraBits = { 2, 3, 7 };
        private static readonly byte[] CodeLengthRepeatOffsets = { 3, 3, 11 };
        private static readonly uint[] BitMask =
        {
            0,
            0x000001, 0x000003, 0x000007, 0x00000f,
            0x00001f, 0x00003f, 0x00007f, 0x0000ff,
            0x0001ff, 0x0003ff, 0x0007ff, 0x000fff,
            0x001fff, 0x003fff, 0x007fff, 0x00ffff,
            0x01ffff, 0x03ffff, 0x07ffff, 0x0fffff,
            0x1fffff, 0x3fffff, 0x7fffff, 0xffffff
        };

        private sealed class Meta
        {
            public int ColorCacheSize;
            public int ColorCacheShift;
            public uint[] ColorCache;
            public int HuffmanBits;
            public int HuffmanXSize;
            public int HuffmanMask;
            public int[] HuffmanImage;
            public int NumGroups;
            public int[] Trees;
            public bool[] TrivialLiteral;
            public bool[] TrivialCode;
            public uint[] LiteralArb;
        }

        private struct Transform
        {
            public int Type;
            public int Bits;
            public int XSize;
            public int YSize;
            public uint[] Data;
        }

        private byte[] buf;
        private int start;
        private int len;
        private int pos;
        private ulong val;
        private int bitPos;
        private bool eos;

        private int[] huff = new int[4096];
        private int huffUsed;
        private int[] sharedSingle;
        private int[] codeLengths = new int[NumLiteralCodes + NumLengthCodes + (1 << 11)];
        private readonly int[] sorted = new int[NumLiteralCodes + NumLengthCodes + (1 << 11)];
        private readonly int[] codeLengthCodeLengths = new int[19];
        private readonly int[] lengthsTable = new int[1 << LengthsTableBits];
        private readonly int[] count = new int[MaxAllowedCodeLength + 1];
        private readonly int[] offset = new int[MaxAllowedCodeLength + 1];
        private readonly Transform[] transforms = new Transform[4];
        private int nextTransform;
        private uint transformsSeen;
        private string error;

        public static bool DecodeImage(byte[] data, int off, int length, int expectedWidth, int expectedHeight, byte[] rgba, out string error)
        {
            WebPLosslessDecoder dec = new WebPLosslessDecoder();
            dec.InitBitReader(data, off, length);
            if (dec.ReadBits(8) != 0x2f)
            {
                error = "invalid VP8L signature";
                return false;
            }
            int w = (int)dec.ReadBits(14) + 1;
            int h = (int)dec.ReadBits(14) + 1;
            dec.ReadBits(1);
            if (dec.ReadBits(3) != 0 || dec.eos)
            {
                error = "invalid VP8L header";
                return false;
            }
            if (w != expectedWidth || h != expectedHeight)
            {
                error = "VP8L frame size mismatch";
                return false;
            }
            uint[] argb;
            if (!dec.DecodeLevel0(w, h, false, out argb))
            {
                error = dec.error ?? "invalid lossless bitstream";
                return false;
            }
            int n = w * h;
            for (int i = 0; i < n; ++i)
            {
                uint p = argb[i];
                int o = i * 4;
                rgba[o] = (byte)(p >> 16);
                rgba[o + 1] = (byte)(p >> 8);
                rgba[o + 2] = (byte)p;
                rgba[o + 3] = (byte)(p >> 24);
            }
            error = null;
            return true;
        }

        public static bool DecodeAlpha(byte[] data, int off, int length, int width, int height, byte[] alpha, out string error)
        {
            WebPLosslessDecoder dec = new WebPLosslessDecoder();
            dec.InitBitReader(data, off, length);
            uint[] argb;
            if (!dec.DecodeLevel0(width, height, true, out argb))
            {
                error = dec.error ?? "invalid lossless alpha bitstream";
                return false;
            }
            int n = width * height;
            for (int i = 0; i < n; ++i)
            {
                alpha[i] = (byte)(argb[i] >> 8);
            }
            error = null;
            return true;
        }

        private bool Fail(string message)
        {
            if (error == null)
            {
                error = message;
            }
            return false;
        }

        private void InitBitReader(byte[] data, int off, int length)
        {
            buf = data;
            start = off;
            len = length;
            val = 0;
            bitPos = 0;
            eos = false;
            int n = length > 8 ? 8 : length;
            ulong v = 0;
            for (int i = 0; i < n; ++i)
            {
                v |= (ulong)data[off + i] << (8 * i);
            }
            val = v;
            pos = n;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private uint PrefetchBits()
        {
            return (uint)(val >> (bitPos & 63));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private bool IsEndOfStream()
        {
            return eos || (pos == len && bitPos > 64);
        }

        private void ShiftBytes()
        {
            while (bitPos >= 8 && pos < len)
            {
                val >>= 8;
                val |= (ulong)buf[start + pos] << 56;
                ++pos;
                bitPos -= 8;
            }
            if (IsEndOfStream())
            {
                eos = true;
                bitPos = 0;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void FillBitWindow()
        {
            if (bitPos >= 32)
            {
                DoFillBitWindow();
            }
        }

        private void DoFillBitWindow()
        {
            if (pos + 8 < len)
            {
                int p = start + pos;
                byte[] b = buf;
                val >>= 32;
                bitPos -= 32;
                val |= (ulong)(uint)(b[p] | (b[p + 1] << 8) | (b[p + 2] << 16) | (b[p + 3] << 24)) << 32;
                pos += 4;
                return;
            }
            ShiftBytes();
        }

        private uint ReadBits(int nBits)
        {
            if (!eos && nBits <= 24)
            {
                uint v = PrefetchBits() & BitMask[nBits];
                bitPos += nBits;
                ShiftBytes();
                return v;
            }
            eos = true;
            bitPos = 0;
            return 0;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private int ReadSymbol(int table)
        {
            int[] h = huff;
            uint v = PrefetchBits();
            int idx = table + (int)(v & HuffmanTableMask);
            int e = h[idx];
            int nbits = (e & 0xff) - HuffmanTableBits;
            if (nbits > 0)
            {
                bitPos += HuffmanTableBits;
                v = PrefetchBits();
                idx += (int)((uint)e >> 16);
                idx += (int)(v & ((1u << nbits) - 1));
                e = h[idx];
            }
            bitPos += e & 0xff;
            return (int)((uint)e >> 16);
        }

        private static int SubSampleSize(int size, int bits)
        {
            return (size + (1 << bits) - 1) >> bits;
        }

        private bool DecodeLevel0(int xsize, int ysize, bool isAlpha, out uint[] result)
        {
            result = null;
            int transformXSize = xsize;
            while (ReadBits(1) != 0)
            {
                if (!ReadTransform(ref transformXSize, ysize))
                {
                    return Fail("invalid lossless transform");
                }
            }
            Meta meta;
            if (!ReadStreamHeader(transformXSize, ysize, true, out meta))
            {
                return false;
            }
            int finalSize = xsize * ysize;
            uint[] data = new uint[Math.Max(finalSize, transformXSize * ysize)];
            bool use8b = false;
            if (isAlpha && nextTransform == 1 && transforms[0].Type == 3 && meta.ColorCacheSize == 0)
            {
                use8b = true;
                for (int i = 0; i < meta.NumGroups; ++i)
                {
                    int t = i * 5;
                    if ((huff[meta.Trees[t + 1]] & 0xff) > 0 || (huff[meta.Trees[t + 2]] & 0xff) > 0 || (huff[meta.Trees[t + 3]] & 0xff) > 0)
                    {
                        use8b = false;
                        break;
                    }
                }
            }
            bool ok = use8b
                ? DecodeAlphaData(meta, data, transformXSize, ysize)
                : DecodeImageData(meta, data, transformXSize, ysize);
            if (!ok)
            {
                return Fail("invalid lossless image data");
            }
            for (int n = nextTransform - 1; n >= 0; --n)
            {
                InverseTransform(ref transforms[n], data, ysize);
            }
            result = data;
            return true;
        }

        private bool DecodeSubImage(int xsize, int ysize, out uint[] result)
        {
            result = null;
            Meta meta;
            if (!ReadStreamHeader(xsize, ysize, false, out meta))
            {
                return false;
            }
            uint[] data = new uint[xsize * ysize];
            if (!DecodeImageData(meta, data, xsize, ysize) || eos)
            {
                return Fail("invalid lossless sub-image data");
            }
            result = data;
            return true;
        }

        private bool ReadStreamHeader(int xsize, int ysize, bool isLevel0, out Meta meta)
        {
            meta = null;
            int colorCacheBits = 0;
            if (ReadBits(1) != 0)
            {
                colorCacheBits = (int)ReadBits(4);
                if (colorCacheBits < 1 || colorCacheBits > 11)
                {
                    return Fail("invalid color cache size");
                }
            }
            Meta m = new Meta();
            if (!ReadHuffmanCodes(m, xsize, ysize, colorCacheBits, isLevel0))
            {
                return Fail("invalid Huffman codes");
            }
            if (colorCacheBits > 0)
            {
                m.ColorCacheSize = 1 << colorCacheBits;
                m.ColorCacheShift = 32 - colorCacheBits;
                m.ColorCache = new uint[m.ColorCacheSize];
            }
            m.HuffmanXSize = SubSampleSize(xsize, m.HuffmanBits);
            m.HuffmanMask = m.HuffmanBits == 0 ? ~0 : (1 << m.HuffmanBits) - 1;
            meta = m;
            return true;
        }

        private bool ReadTransform(ref int xsize, int ysize)
        {
            int type = (int)ReadBits(2);
            if ((transformsSeen & (1u << type)) != 0)
            {
                return false;
            }
            transformsSeen |= 1u << type;
            Transform t = new Transform();
            t.Type = type;
            t.XSize = xsize;
            t.YSize = ysize;
            bool ok = true;
            switch (type)
            {
                case 0:
                case 1:
                {
                    t.Bits = 2 + (int)ReadBits(3);
                    uint[] sub;
                    ok = DecodeSubImage(SubSampleSize(t.XSize, t.Bits), SubSampleSize(t.YSize, t.Bits), out sub);
                    t.Data = sub;
                    break;
                }
                case 3:
                {
                    int numColors = (int)ReadBits(8) + 1;
                    int bits = (numColors > 16) ? 0 : (numColors > 4) ? 1 : (numColors > 2) ? 2 : 3;
                    xsize = SubSampleSize(t.XSize, bits);
                    t.Bits = bits;
                    uint[] sub;
                    ok = DecodeSubImage(numColors, 1, out sub);
                    if (ok)
                    {
                        int finalNumColors = 1 << (8 >> bits);
                        uint[] map = new uint[finalNumColors];
                        map[0] = sub[0];
                        for (int i = 1; i < numColors; ++i)
                        {
                            uint a = sub[i];
                            uint b = map[i - 1];
                            uint ag = (a & 0xff00ff00u) + (b & 0xff00ff00u);
                            uint rb = (a & 0x00ff00ffu) + (b & 0x00ff00ffu);
                            map[i] = (ag & 0xff00ff00u) | (rb & 0x00ff00ffu);
                        }
                        t.Data = map;
                    }
                    break;
                }
                default:
                    break;
            }
            transforms[nextTransform++] = t;
            return ok;
        }

        private bool ReadHuffmanCodes(Meta m, int xsize, int ysize, int colorCacheBits, bool allowRecursion)
        {
            int numGroups = 1;
            int numGroupsMax = 1;
            int[] mapping = null;
            if (allowRecursion && ReadBits(1) != 0)
            {
                int precision = 2 + (int)ReadBits(3);
                int hx = SubSampleSize(xsize, precision);
                int hy = SubSampleSize(ysize, precision);
                uint[] himg;
                if (!DecodeSubImage(hx, hy, out himg))
                {
                    return false;
                }
                m.HuffmanBits = precision;
                int pixs = hx * hy;
                int[] image = new int[pixs];
                for (int i = 0; i < pixs; ++i)
                {
                    int group = (int)((himg[i] >> 8) & 0xffff);
                    image[i] = group;
                    if (group >= numGroupsMax)
                    {
                        numGroupsMax = group + 1;
                    }
                }
                if (numGroupsMax > 1000 || numGroupsMax > (long)xsize * ysize)
                {
                    mapping = new int[numGroupsMax];
                    for (int i = 0; i < numGroupsMax; ++i)
                    {
                        mapping[i] = -1;
                    }
                    numGroups = 0;
                    for (int i = 0; i < pixs; ++i)
                    {
                        int g = image[i];
                        if (mapping[g] == -1)
                        {
                            mapping[g] = numGroups++;
                        }
                        image[i] = mapping[g];
                    }
                }
                else
                {
                    numGroups = numGroupsMax;
                }
                m.HuffmanImage = image;
            }
            if (eos)
            {
                return false;
            }
            m.NumGroups = numGroups;
            m.Trees = new int[numGroups * 5];
            m.TrivialLiteral = new bool[numGroups];
            m.TrivialCode = new bool[numGroups];
            m.LiteralArb = new uint[numGroups];
            for (int i = 0; i < numGroupsMax; ++i)
            {
                if (mapping != null && mapping[i] == -1)
                {
                    for (int j = 0; j < 5; ++j)
                    {
                        int alphabet = AlphabetSize[j];
                        if (j == 0 && colorCacheBits > 0)
                        {
                            alphabet += 1 << colorCacheBits;
                        }
                        int dummy;
                        if (ReadHuffmanCode(alphabet, false, out dummy) == 0)
                        {
                            return false;
                        }
                    }
                }
                else
                {
                    int g = mapping == null ? i : mapping[i];
                    bool isTrivialLiteral = true;
                    int totalSize = 0;
                    for (int j = 0; j < 5; ++j)
                    {
                        int alphabet = AlphabetSize[j];
                        if (j == 0 && colorCacheBits > 0)
                        {
                            alphabet += 1 << colorCacheBits;
                        }
                        int tableOffset;
                        if (ReadHuffmanCode(alphabet, true, out tableOffset) == 0)
                        {
                            return false;
                        }
                        m.Trees[g * 5 + j] = tableOffset;
                        int rootBits = huff[tableOffset] & 0xff;
                        if (isTrivialLiteral && LiteralMap[j] == 1)
                        {
                            isTrivialLiteral = rootBits == 0;
                        }
                        totalSize += rootBits;
                    }
                    m.TrivialLiteral[g] = isTrivialLiteral;
                    m.TrivialCode[g] = false;
                    if (isTrivialLiteral)
                    {
                        uint red = (uint)huff[m.Trees[g * 5 + 1]] >> 16;
                        uint blue = (uint)huff[m.Trees[g * 5 + 2]] >> 16;
                        uint alpha = (uint)huff[m.Trees[g * 5 + 3]] >> 16;
                        uint arb = (alpha << 24) | (red << 16) | blue;
                        uint green = (uint)huff[m.Trees[g * 5]] >> 16;
                        if (totalSize == 0 && green < NumLiteralCodes)
                        {
                            m.TrivialCode[g] = true;
                            arb |= green << 8;
                        }
                        m.LiteralArb[g] = arb;
                    }
                }
            }
            return true;
        }

        private int ReadHuffmanCode(int alphabetSize, bool store, out int tableOffset)
        {
            tableOffset = 0;
            int[] cl = codeLengths;
            Array.Clear(cl, 0, alphabetSize);
            bool ok;
            if (ReadBits(1) != 0)
            {
                int numSymbols = (int)ReadBits(1) + 1;
                int firstSymbolLenCode = (int)ReadBits(1);
                int symbol = (int)ReadBits(firstSymbolLenCode == 0 ? 1 : 8);
                cl[symbol] = 1;
                if (numSymbols == 2)
                {
                    symbol = (int)ReadBits(8);
                    cl[symbol] = 1;
                }
                ok = true;
            }
            else
            {
                int[] clcl = codeLengthCodeLengths;
                Array.Clear(clcl, 0, clcl.Length);
                int numCodes = (int)ReadBits(4) + 4;
                for (int i = 0; i < numCodes; ++i)
                {
                    clcl[CodeLengthCodeOrder[i]] = (int)ReadBits(3);
                }
                ok = ReadHuffmanCodeLengths(clcl, alphabetSize);
            }
            ok = ok && !eos;
            int size = 0;
            if (ok)
            {
                size = BuildHuffmanTable(null, 0, HuffmanTableBits, cl, alphabetSize);
                int single = size != 0 && store ? SingleSymbol(cl, alphabetSize) : -1;
                if (single >= 0)
                {
                    if (sharedSingle == null)
                    {
                        sharedSingle = new int[codeLengths.Length];
                        for (int i = 0; i < sharedSingle.Length; ++i)
                        {
                            sharedSingle[i] = -1;
                        }
                    }
                    if (sharedSingle[single] < 0)
                    {
                        EnsureHuffCapacity(huffUsed + size);
                        BuildHuffmanTable(huff, huffUsed, HuffmanTableBits, cl, alphabetSize);
                        sharedSingle[single] = huffUsed;
                        huffUsed += size;
                    }
                    tableOffset = sharedSingle[single];
                }
                else if (size != 0 && store)
                {
                    if (huffUsed + size > MaxHuffmanEntries)
                    {
                        error = "lossless Huffman tables too large";
                        return 0;
                    }
                    EnsureHuffCapacity(huffUsed + size + (1 << HuffmanTableBits) + (1 << MaxAllowedCodeLength));
                    int built = BuildHuffmanTable(huff, huffUsed, HuffmanTableBits, cl, alphabetSize);
                    tableOffset = huffUsed;
                    huffUsed += Math.Max(size, built);
                }
            }
            if (!ok || size == 0)
            {
                return 0;
            }
            return size;
        }

        private void EnsureHuffCapacity(int need)
        {
            if (need > huff.Length)
            {
                int newLen = huff.Length;
                while (newLen < need)
                {
                    newLen *= 2;
                }
                int maxLen = MaxHuffmanEntries + (1 << HuffmanTableBits) + (1 << MaxAllowedCodeLength);
                if (newLen > maxLen)
                {
                    newLen = Math.Max(maxLen, need);
                }
                Array.Resize(ref huff, newLen);
            }
        }

        private static int SingleSymbol(int[] lengths, int size)
        {
            int symbol = -1;
            for (int i = 0; i < size; ++i)
            {
                if (lengths[i] != 0)
                {
                    if (symbol >= 0)
                    {
                        return -1;
                    }
                    symbol = i;
                }
            }
            return symbol;
        }

        private bool ReadHuffmanCodeLengths(int[] clcl, int numSymbols)
        {
            int[] table = lengthsTable;
            if (BuildHuffmanTable(table, 0, LengthsTableBits, clcl, 19) == 0)
            {
                return false;
            }
            int maxSymbol;
            if (ReadBits(1) != 0)
            {
                int lengthNBits = 2 + 2 * (int)ReadBits(3);
                maxSymbol = 2 + (int)ReadBits(lengthNBits);
                if (maxSymbol > numSymbols)
                {
                    return false;
                }
            }
            else
            {
                maxSymbol = numSymbols;
            }
            int[] cl = codeLengths;
            int symbol = 0;
            int prevCodeLen = 8;
            while (symbol < numSymbols)
            {
                if (maxSymbol-- == 0)
                {
                    break;
                }
                FillBitWindow();
                int e = table[PrefetchBits() & ((1 << LengthsTableBits) - 1)];
                bitPos += e & 0xff;
                int codeLen = (int)((uint)e >> 16);
                if (codeLen < 16)
                {
                    cl[symbol++] = codeLen;
                    if (codeLen != 0)
                    {
                        prevCodeLen = codeLen;
                    }
                }
                else
                {
                    bool usePrev = codeLen == 16;
                    int slot = codeLen - 16;
                    int repeat = (int)ReadBits(CodeLengthExtraBits[slot]) + CodeLengthRepeatOffsets[slot];
                    if (symbol + repeat > numSymbols)
                    {
                        return false;
                    }
                    int length = usePrev ? prevCodeLen : 0;
                    while (repeat-- > 0)
                    {
                        cl[symbol++] = length;
                    }
                }
            }
            return true;
        }

        private static int GetNextKey(int key, int len)
        {
            int step = 1 << (len - 1);
            while ((key & step) != 0)
            {
                step >>= 1;
            }
            return step != 0 ? (key & (step - 1)) + step : key;
        }

        private static void ReplicateValue(int[] table, int at, int step, int end, int code)
        {
            do
            {
                end -= step;
                table[at + end] = code;
            }
            while (end > 0);
        }

        private int NextTableBitSize(int len, int rootBits)
        {
            int left = 1 << (len - rootBits);
            while (len < MaxAllowedCodeLength)
            {
                left -= count[len];
                if (left <= 0)
                {
                    break;
                }
                ++len;
                left <<= 1;
            }
            return len - rootBits;
        }

        private int BuildHuffmanTable(int[] root, int rootOff, int rootBits, int[] lengths, int lengthsSize)
        {
            int totalSize = 1 << rootBits;
            int[] cnt = count;
            int[] offs = offset;
            Array.Clear(cnt, 0, cnt.Length);
            for (int s = 0; s < lengthsSize; ++s)
            {
                int l = lengths[s];
                if (l > MaxAllowedCodeLength || l < 0)
                {
                    return 0;
                }
                ++cnt[l];
            }
            if (cnt[0] == lengthsSize)
            {
                return 0;
            }
            offs[1] = 0;
            for (int l = 1; l < MaxAllowedCodeLength; ++l)
            {
                if (cnt[l] > (1 << l))
                {
                    return 0;
                }
                offs[l + 1] = offs[l] + cnt[l];
            }
            int[] srt = sorted;
            for (int s = 0; s < lengthsSize; ++s)
            {
                int l = lengths[s];
                if (l > 0)
                {
                    if (root != null)
                    {
                        if (offs[l] >= lengthsSize)
                        {
                            return 0;
                        }
                        srt[offs[l]++] = s;
                    }
                    else
                    {
                        offs[l]++;
                    }
                }
            }
            if (offs[MaxAllowedCodeLength] == 1)
            {
                if (root != null)
                {
                    ReplicateValue(root, rootOff, 1, totalSize, srt[0] << 16);
                }
                return totalSize;
            }
            {
                int table = rootOff;
                int low = -1;
                int mask = totalSize - 1;
                int key = 0;
                int numNodes = 1;
                int numOpen = 1;
                int tableBits = rootBits;
                int tableSize = 1 << tableBits;
                int symbol = 0;
                int len;
                int step;
                for (len = 1, step = 2; len <= rootBits; ++len, step <<= 1)
                {
                    numOpen <<= 1;
                    numNodes += numOpen;
                    numOpen -= cnt[len];
                    if (numOpen < 0)
                    {
                        return 0;
                    }
                    if (root == null)
                    {
                        continue;
                    }
                    for (; cnt[len] > 0; --cnt[len])
                    {
                        ReplicateValue(root, table + key, step, tableSize, len | (srt[symbol++] << 16));
                        key = GetNextKey(key, len);
                    }
                }
                for (len = rootBits + 1, step = 2; len <= MaxAllowedCodeLength; ++len, step <<= 1)
                {
                    numOpen <<= 1;
                    numNodes += numOpen;
                    numOpen -= cnt[len];
                    if (numOpen < 0)
                    {
                        return 0;
                    }
                    for (; cnt[len] > 0; --cnt[len])
                    {
                        if ((key & mask) != low)
                        {
                            if (root != null)
                            {
                                table += tableSize;
                            }
                            tableBits = NextTableBitSize(len, rootBits);
                            tableSize = 1 << tableBits;
                            totalSize += tableSize;
                            low = key & mask;
                            if (root != null)
                            {
                                root[rootOff + low] = (tableBits + rootBits) | (((table - rootOff) - low) << 16);
                            }
                        }
                        if (root != null)
                        {
                            ReplicateValue(root, table + (key >> rootBits), step, tableSize, (len - rootBits) | (srt[symbol++] << 16));
                        }
                        key = GetNextKey(key, len);
                    }
                }
                if (numNodes != 2 * offs[MaxAllowedCodeLength] - 1)
                {
                    return 0;
                }
            }
            return totalSize;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static int GetMetaIndex(Meta m, int x, int y)
        {
            if (m.HuffmanBits == 0)
            {
                return 0;
            }
            return m.HuffmanImage[m.HuffmanXSize * (y >> m.HuffmanBits) + (x >> m.HuffmanBits)];
        }

        private int GetCopyDistance(int symbol)
        {
            if (symbol < 4)
            {
                return symbol + 1;
            }
            int extraBits = (symbol - 2) >> 1;
            int off = (2 + (symbol & 1)) << extraBits;
            return off + (int)ReadBits(extraBits) + 1;
        }

        private static int PlaneCodeToDistance(int xsize, int planeCode)
        {
            if (planeCode > 120)
            {
                return planeCode - 120;
            }
            int distCode = CodeToPlane[planeCode - 1];
            int yoffset = distCode >> 4;
            int xoffset = 8 - (distCode & 0xf);
            int dist = yoffset * xsize + xoffset;
            return (dist >= 1) ? dist : 1;
        }

        private static void CopyBlock(uint[] data, int dst, int dist, int length)
        {
            int src = dst - dist;
            if (dist >= length)
            {
                Array.Copy(data, src, data, dst, length);
            }
            else
            {
                for (int i = 0; i < length; ++i)
                {
                    data[dst + i] = data[src + i];
                }
            }
        }

        private bool DecodeImageData(Meta m, uint[] data, int width, int height)
        {
            int src = 0;
            int lastCached = 0;
            int srcEnd = width * height;
            int srcLast = srcEnd;
            int col = 0;
            int row = 0;
            const int lenCodeLimit = NumLiteralCodes + NumLengthCodes;
            int colorCacheLimit = lenCodeLimit + m.ColorCacheSize;
            uint[] cache = m.ColorCache;
            int cacheShift = m.ColorCacheShift;
            int mask = m.HuffmanMask;
            int[] trees = m.Trees;
            int g = (src < srcLast) ? GetMetaIndex(m, col, row) : 0;
            while (src < srcLast)
            {
                if ((col & mask) == 0)
                {
                    g = GetMetaIndex(m, col, row);
                }
                int code;
                bool literalDone = false;
                if (m.TrivialCode[g])
                {
                    data[src] = m.LiteralArb[g];
                    literalDone = true;
                    code = 0;
                }
                else
                {
                    FillBitWindow();
                    code = ReadSymbol(trees[g * 5]);
                    if (IsEndOfStream())
                    {
                        break;
                    }
                }
                if (literalDone || code < NumLiteralCodes)
                {
                    if (!literalDone)
                    {
                        if (m.TrivialLiteral[g])
                        {
                            data[src] = m.LiteralArb[g] | ((uint)code << 8);
                        }
                        else
                        {
                            int red = ReadSymbol(trees[g * 5 + 1]);
                            FillBitWindow();
                            int blue = ReadSymbol(trees[g * 5 + 2]);
                            int alpha = ReadSymbol(trees[g * 5 + 3]);
                            if (IsEndOfStream())
                            {
                                break;
                            }
                            data[src] = ((uint)alpha << 24) | ((uint)red << 16) | ((uint)code << 8) | (uint)blue;
                        }
                    }
                    ++src;
                    ++col;
                    if (col >= width)
                    {
                        col = 0;
                        ++row;
                        if (cache != null)
                        {
                            while (lastCached < src)
                            {
                                uint c = data[lastCached++];
                                cache[(int)((c * 0x1e35a7bdu) >> cacheShift)] = c;
                            }
                        }
                    }
                }
                else if (code < lenCodeLimit)
                {
                    int length = GetCopyDistance(code - NumLiteralCodes);
                    int distSymbol = ReadSymbol(trees[g * 5 + 4]);
                    FillBitWindow();
                    int distCode = GetCopyDistance(distSymbol);
                    int dist = PlaneCodeToDistance(width, distCode);
                    if (IsEndOfStream())
                    {
                        break;
                    }
                    if (src < dist || srcEnd - src < length)
                    {
                        return false;
                    }
                    CopyBlock(data, src, dist, length);
                    src += length;
                    col += length;
                    while (col >= width)
                    {
                        col -= width;
                        ++row;
                    }
                    if ((col & mask) != 0)
                    {
                        g = GetMetaIndex(m, col, row);
                    }
                    if (cache != null)
                    {
                        while (lastCached < src)
                        {
                            uint c = data[lastCached++];
                            cache[(int)((c * 0x1e35a7bdu) >> cacheShift)] = c;
                        }
                    }
                }
                else if (code < colorCacheLimit)
                {
                    int key = code - lenCodeLimit;
                    while (lastCached < src)
                    {
                        uint c = data[lastCached++];
                        cache[(int)((c * 0x1e35a7bdu) >> cacheShift)] = c;
                    }
                    data[src] = cache[key];
                    ++src;
                    ++col;
                    if (col >= width)
                    {
                        col = 0;
                        ++row;
                        while (lastCached < src)
                        {
                            uint c = data[lastCached++];
                            cache[(int)((c * 0x1e35a7bdu) >> cacheShift)] = c;
                        }
                    }
                }
                else
                {
                    return false;
                }
            }
            eos = IsEndOfStream();
            return !eos;
        }

        private bool DecodeAlphaData(Meta m, uint[] data, int width, int height)
        {
            int p = 0;
            int end = width * height;
            int last = end;
            int col = 0;
            int row = 0;
            const int lenCodeLimit = NumLiteralCodes + NumLengthCodes;
            int mask = m.HuffmanMask;
            int[] trees = m.Trees;
            int g = (p < last) ? GetMetaIndex(m, col, row) : 0;
            while (!eos && p < last)
            {
                if ((col & mask) == 0)
                {
                    g = GetMetaIndex(m, col, row);
                }
                FillBitWindow();
                int code = ReadSymbol(trees[g * 5]);
                if (code < NumLiteralCodes)
                {
                    data[p] = m.LiteralArb[g] | ((uint)code << 8);
                    ++p;
                    ++col;
                    if (col >= width)
                    {
                        col = 0;
                        ++row;
                    }
                }
                else if (code < lenCodeLimit)
                {
                    int length = GetCopyDistance(code - NumLiteralCodes);
                    int distSymbol = ReadSymbol(trees[g * 5 + 4]);
                    FillBitWindow();
                    int distCode = GetCopyDistance(distSymbol);
                    int dist = PlaneCodeToDistance(width, distCode);
                    if (p >= dist && end - p >= length)
                    {
                        CopyBlock(data, p, dist, length);
                    }
                    else
                    {
                        return false;
                    }
                    p += length;
                    col += length;
                    while (col >= width)
                    {
                        col -= width;
                        ++row;
                    }
                    if (p < last && (col & mask) != 0)
                    {
                        g = GetMetaIndex(m, col, row);
                    }
                }
                else
                {
                    return false;
                }
                eos = IsEndOfStream();
            }
            eos = IsEndOfStream();
            return !(eos && p < end);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static uint AddPixels(uint a, uint b)
        {
            uint ag = (a & 0xff00ff00u) + (b & 0xff00ff00u);
            uint rb = (a & 0x00ff00ffu) + (b & 0x00ff00ffu);
            return (ag & 0xff00ff00u) | (rb & 0x00ff00ffu);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static uint Average2(uint a0, uint a1)
        {
            return (((a0 ^ a1) & 0xfefefefeu) >> 1) + (a0 & a1);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static uint Clip255(uint a)
        {
            if (a < 256)
            {
                return a;
            }
            return ~a >> 24;
        }

        private static uint ClampedAddSubtractFull(uint c0, uint c1, uint c2)
        {
            uint a = Clip255((c0 >> 24) + 0u - (c2 >> 24) + (c1 >> 24));
            uint r = Clip255(((c0 >> 16) & 0xff) + ((c1 >> 16) & 0xff) - ((c2 >> 16) & 0xff));
            uint g = Clip255(((c0 >> 8) & 0xff) + ((c1 >> 8) & 0xff) - ((c2 >> 8) & 0xff));
            uint b = Clip255((c0 & 0xff) + (c1 & 0xff) - (c2 & 0xff));
            return (a << 24) | (r << 16) | (g << 8) | b;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static uint AddSubtractComponentHalf(int a, int b)
        {
            return Clip255((uint)(a + (a - b) / 2));
        }

        private static uint ClampedAddSubtractHalf(uint c0, uint c1, uint c2)
        {
            uint ave = Average2(c0, c1);
            uint a = AddSubtractComponentHalf((int)(ave >> 24), (int)(c2 >> 24));
            uint r = AddSubtractComponentHalf((int)((ave >> 16) & 0xff), (int)((c2 >> 16) & 0xff));
            uint g = AddSubtractComponentHalf((int)((ave >> 8) & 0xff), (int)((c2 >> 8) & 0xff));
            uint b = AddSubtractComponentHalf((int)(ave & 0xff), (int)(c2 & 0xff));
            return (a << 24) | (r << 16) | (g << 8) | b;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static int Sub3(int a, int b, int c)
        {
            int pb = b - c;
            int pa = a - c;
            return Math.Abs(pb) - Math.Abs(pa);
        }

        private static uint Select(uint a, uint b, uint c)
        {
            int paMinusPb =
                Sub3((int)(a >> 24), (int)(b >> 24), (int)(c >> 24)) +
                Sub3((int)((a >> 16) & 0xff), (int)((b >> 16) & 0xff), (int)((c >> 16) & 0xff)) +
                Sub3((int)((a >> 8) & 0xff), (int)((b >> 8) & 0xff), (int)((c >> 8) & 0xff)) +
                Sub3((int)(a & 0xff), (int)(b & 0xff), (int)(c & 0xff));
            return (paMinusPb <= 0) ? a : b;
        }

        private static void PredictorAddSegment(int mode, uint[] d, int i, int end, int width)
        {
            switch (mode)
            {
                case 0:
                    for (; i < end; ++i)
                    {
                        d[i] = AddPixels(d[i], ArgbBlack);
                    }
                    break;
                case 1:
                    for (; i < end; ++i)
                    {
                        d[i] = AddPixels(d[i], d[i - 1]);
                    }
                    break;
                case 2:
                    for (; i < end; ++i)
                    {
                        d[i] = AddPixels(d[i], d[i - width]);
                    }
                    break;
                case 3:
                    for (; i < end; ++i)
                    {
                        d[i] = AddPixels(d[i], d[i - width + 1]);
                    }
                    break;
                case 4:
                    for (; i < end; ++i)
                    {
                        d[i] = AddPixels(d[i], d[i - width - 1]);
                    }
                    break;
                case 5:
                    for (; i < end; ++i)
                    {
                        d[i] = AddPixels(d[i], Average2(Average2(d[i - 1], d[i - width + 1]), d[i - width]));
                    }
                    break;
                case 6:
                    for (; i < end; ++i)
                    {
                        d[i] = AddPixels(d[i], Average2(d[i - 1], d[i - width - 1]));
                    }
                    break;
                case 7:
                    for (; i < end; ++i)
                    {
                        d[i] = AddPixels(d[i], Average2(d[i - 1], d[i - width]));
                    }
                    break;
                case 8:
                    for (; i < end; ++i)
                    {
                        d[i] = AddPixels(d[i], Average2(d[i - width - 1], d[i - width]));
                    }
                    break;
                case 9:
                    for (; i < end; ++i)
                    {
                        d[i] = AddPixels(d[i], Average2(d[i - width], d[i - width + 1]));
                    }
                    break;
                case 10:
                    for (; i < end; ++i)
                    {
                        d[i] = AddPixels(d[i], Average2(Average2(d[i - 1], d[i - width - 1]), Average2(d[i - width], d[i - width + 1])));
                    }
                    break;
                case 11:
                    for (; i < end; ++i)
                    {
                        d[i] = AddPixels(d[i], Select(d[i - width], d[i - 1], d[i - width - 1]));
                    }
                    break;
                case 12:
                    for (; i < end; ++i)
                    {
                        d[i] = AddPixels(d[i], ClampedAddSubtractFull(d[i - 1], d[i - width], d[i - width - 1]));
                    }
                    break;
                case 13:
                    for (; i < end; ++i)
                    {
                        d[i] = AddPixels(d[i], ClampedAddSubtractHalf(d[i - 1], d[i - width], d[i - width - 1]));
                    }
                    break;
                default:
                    for (; i < end; ++i)
                    {
                        d[i] = AddPixels(d[i], ArgbBlack);
                    }
                    break;
            }
        }

        private static void InverseTransform(ref Transform t, uint[] d, int height)
        {
            int width = t.XSize;
            switch (t.Type)
            {
                case 2:
                {
                    int n = width * height;
                    for (int i = 0; i < n; ++i)
                    {
                        uint argb = d[i];
                        uint green = (argb >> 8) & 0xff;
                        uint redBlue = argb & 0x00ff00ffu;
                        redBlue += (green << 16) | green;
                        redBlue &= 0x00ff00ffu;
                        d[i] = (argb & 0xff00ff00u) | redBlue;
                    }
                    break;
                }
                case 0:
                {
                    d[0] = AddPixels(d[0], ArgbBlack);
                    PredictorAddSegment(1, d, 1, width, width);
                    int tileWidth = 1 << t.Bits;
                    int mask = tileWidth - 1;
                    int tilesPerRow = SubSampleSize(width, t.Bits);
                    uint[] modes = t.Data;
                    for (int y = 1; y < height; ++y)
                    {
                        int rowStart = y * width;
                        int modeBase = (y >> t.Bits) * tilesPerRow;
                        d[rowStart] = AddPixels(d[rowStart], d[rowStart - width]);
                        int x = 1;
                        int modeIdx = modeBase;
                        while (x < width)
                        {
                            int mode = (int)((modes[modeIdx++] >> 8) & 0xf);
                            int xEnd = (x & ~mask) + tileWidth;
                            if (xEnd > width)
                            {
                                xEnd = width;
                            }
                            PredictorAddSegment(mode, d, rowStart + x, rowStart + xEnd, width);
                            x = xEnd;
                        }
                    }
                    break;
                }
                case 1:
                {
                    int tileWidth = 1 << t.Bits;
                    int tilesPerRow = SubSampleSize(width, t.Bits);
                    uint[] codes = t.Data;
                    for (int y = 0; y < height; ++y)
                    {
                        int predRow = (y >> t.Bits) * tilesPerRow;
                        int rowStart = y * width;
                        for (int x = 0; x < width; x += tileWidth)
                        {
                            uint code = codes[predRow + (x >> t.Bits)];
                            int g2r = (sbyte)(code & 0xff);
                            int g2b = (sbyte)((code >> 8) & 0xff);
                            int r2b = (sbyte)((code >> 16) & 0xff);
                            int xEnd = Math.Min(width, x + tileWidth);
                            for (int i = rowStart + x; i < rowStart + xEnd; ++i)
                            {
                                uint argb = d[i];
                                int green = (sbyte)(argb >> 8);
                                int newRed = (int)((argb >> 16) & 0xff);
                                int newBlue = (int)(argb & 0xff);
                                newRed += (g2r * green) >> 5;
                                newRed &= 0xff;
                                newBlue += (g2b * green) >> 5;
                                newBlue += (r2b * (sbyte)newRed) >> 5;
                                newBlue &= 0xff;
                                d[i] = (argb & 0xff00ff00u) | ((uint)newRed << 16) | (uint)newBlue;
                            }
                        }
                    }
                    break;
                }
                case 3:
                {
                    uint[] map = t.Data;
                    int bitsPerPixel = 8 >> t.Bits;
                    if (bitsPerPixel < 8)
                    {
                        int packedWidth = SubSampleSize(width, t.Bits);
                        int inStride = packedWidth * height;
                        int outStride = width * height;
                        int srcStart = outStride - inStride;
                        Array.Copy(d, 0, d, srcStart, inStride);
                        int pixelsPerByte = 1 << t.Bits;
                        int countMask = pixelsPerByte - 1;
                        uint bitMask = (1u << bitsPerPixel) - 1;
                        int s = srcStart;
                        int o = 0;
                        for (int y = 0; y < height; ++y)
                        {
                            uint packed = 0;
                            for (int x = 0; x < width; ++x)
                            {
                                if ((x & countMask) == 0)
                                {
                                    packed = (d[s++] >> 8) & 0xff;
                                }
                                d[o++] = map[packed & bitMask];
                                packed >>= bitsPerPixel;
                            }
                        }
                    }
                    else
                    {
                        int n = width * height;
                        for (int i = 0; i < n; ++i)
                        {
                            d[i] = map[(d[i] >> 8) & 0xff];
                        }
                    }
                    break;
                }
            }
        }

        private static readonly byte[] CodeToPlane =
        {
            0x18, 0x07, 0x17, 0x19, 0x28, 0x06, 0x27, 0x29, 0x16, 0x1a,
            0x26, 0x2a, 0x38, 0x05, 0x37, 0x39, 0x15, 0x1b, 0x36, 0x3a,
            0x25, 0x2b, 0x48, 0x04, 0x47, 0x49, 0x14, 0x1c, 0x35, 0x3b,
            0x46, 0x4a, 0x24, 0x2c, 0x58, 0x45, 0x4b, 0x34, 0x3c, 0x03,
            0x57, 0x59, 0x13, 0x1d, 0x56, 0x5a, 0x23, 0x2d, 0x44, 0x4c,
            0x55, 0x5b, 0x33, 0x3d, 0x68, 0x02, 0x67, 0x69, 0x12, 0x1e,
            0x66, 0x6a, 0x22, 0x2e, 0x54, 0x5c, 0x43, 0x4d, 0x65, 0x6b,
            0x32, 0x3e, 0x78, 0x01, 0x77, 0x79, 0x53, 0x5d, 0x11, 0x1f,
            0x64, 0x6c, 0x42, 0x4e, 0x76, 0x7a, 0x21, 0x2f, 0x75, 0x7b,
            0x31, 0x3f, 0x63, 0x6d, 0x52, 0x5e, 0x00, 0x74, 0x7c, 0x41,
            0x4f, 0x10, 0x20, 0x62, 0x6e, 0x30, 0x73, 0x7d, 0x51, 0x5f,
            0x40, 0x72, 0x7e, 0x61, 0x6f, 0x50, 0x71, 0x7f, 0x60, 0x70
        };
    }
}
