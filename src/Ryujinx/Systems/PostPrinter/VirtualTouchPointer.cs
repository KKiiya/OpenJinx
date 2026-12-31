using Ryujinx.HLE.HOS.Services.Hid;
using Ryujinx.HLE.HOS.Services.Hid.Types.SharedMemory.TouchScreen;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace Ryujinx.Ava.Systems.PostPrinter
{
    /// <summary>
    /// Injects virtual touch points directly into Switch HID shared memory (1280x720 space)
    /// without moving or hijacking the host OS mouse cursor.
    /// </summary>
    public static class VirtualTouchPointer
    {
        private static readonly object _lock = new();
        private static bool _active;
        private static bool _touching;
        private static bool _wasTouching;
        private static int _releaseFramesRemaining;
        private static long _frameCounter;
        private static float _x;
        private static float _y;
        private static float _lastTouchX;
        private static float _lastTouchY;

        public static bool IsActive
        {
            get
            {
                lock (_lock)
                {
                    return _active;
                }
            }
        }

        public static void BeginSession()
        {
            lock (_lock)
            {
                _active = true;
                _touching = false;
                _wasTouching = false;
                _releaseFramesRemaining = 0;
            }
        }

        public static void EndSession()
        {
            lock (_lock)
            {
                if (_touching || _wasTouching)
                {
                    _releaseFramesRemaining = Math.Max(_releaseFramesRemaining, 3);
                }

                _touching = false;
                _active = false;
            }
        }

        public static void Press(float x1280, float y720)
        {
            lock (_lock)
            {
                _x = Math.Clamp(x1280, 0f, 1279f);
                _y = Math.Clamp(y720, 0f, 719f);
                _touching = true;
            }
        }

        public static void Move(float x1280, float y720)
        {
            lock (_lock)
            {
                _x = Math.Clamp(x1280, 0f, 1279f);
                _y = Math.Clamp(y720, 0f, 719f);
            }
        }

        public static void Release()
        {
            lock (_lock)
            {
                if (_touching || _wasTouching)
                {
                    _releaseFramesRemaining = Math.Max(_releaseFramesRemaining, 2);
                }

                _touching = false;
            }
        }

        /// <summary>
        /// Called every input tick from AppHost. Returns true when this virtual pointer handled
        /// the touchscreen update for the current frame.
        /// </summary>
        public static bool FeedFrame(TouchDevice touchscreen)
        {
            bool active;
            bool touching;
            bool wasTouching;
            bool emitEnd = false;
            bool emitIdleGap = false;
            float x;
            float y;

            lock (_lock)
            {
                _frameCounter++;

                active = _active;
                touching = _touching;
                wasTouching = _wasTouching;

                if (!active && !wasTouching && _releaseFramesRemaining == 0)
                {
                    return false;
                }

                if (_releaseFramesRemaining > 0)
                {
                    if (wasTouching)
                    {
                        // Guaranteed TouchAttribute.End at the previous touch location so the game
                        // never connects two separate taps/strokes with a stray drag line.
                        emitEnd = true;
                        x = _lastTouchX;
                        y = _lastTouchY;
                        _wasTouching = false;
                        _releaseFramesRemaining--;
                    }
                    else
                    {
                        // At least one empty lifted frame between End and the next Start.
                        emitIdleGap = true;
                        x = _lastTouchX;
                        y = _lastTouchY;
                        _releaseFramesRemaining--;
                    }
                }
                else if (active && touching)
                {
                    x = _x;
                    y = _y;
                    _lastTouchX = x;
                    _lastTouchY = y;
                    _wasTouching = true;
                }
                else if (wasTouching)
                {
                    emitEnd = true;
                    x = _lastTouchX;
                    y = _lastTouchY;
                    _wasTouching = false;
                }
                else
                {
                    emitIdleGap = true;
                    x = _x;
                    y = _y;
                }
            }

            if (emitEnd)
            {
                TouchPoint endPoint = new()
                {
                    Attribute = TouchAttribute.End,
                    X = (uint)MathF.Round(x),
                    Y = (uint)MathF.Round(y),
                    DiameterX = 10,
                    DiameterY = 10,
                    Angle = 90,
                };
                touchscreen.Update(endPoint);
                return true;
            }

            if (emitIdleGap)
            {
                touchscreen.Update();
                return true;
            }

            TouchAttribute attr = !wasTouching ? TouchAttribute.Start : TouchAttribute.None;
            TouchPoint point = new()
            {
                Attribute = attr,
                X = (uint)MathF.Round(x),
                Y = (uint)MathF.Round(y),
                DiameterX = 10,
                DiameterY = 10,
                Angle = 90,
            };
            touchscreen.Update(point);
            return true;
        }

        private static async Task WaitFramesAndDelayAsync(int minFrames, int minMs, CancellationToken ct)
        {
            long startFrame;
            lock (_lock)
            {
                startFrame = _frameCounter;
            }

            if (minMs > 0)
            {
                await Task.Delay(minMs, ct);
            }

            // Wait until the game's input loop has actually consumed at least `minFrames` frames
            // (capped at 400ms so we never stall if emulation pauses).
            int waitedMs = 0;
            while (waitedMs < 400)
            {
                ct.ThrowIfCancellationRequested();
                lock (_lock)
                {
                    if (_frameCounter - startFrame >= minFrames)
                    {
                        return;
                    }
                }

                await Task.Delay(8, ct);
                waitedMs += 8;
            }
        }

        private static async Task WaitReleaseConsumedAsync(int postMs, CancellationToken ct)
        {
            if (postMs > 0)
            {
                await Task.Delay(postMs, ct);
            }

            int waitedMs = 0;
            while (waitedMs < 400)
            {
                ct.ThrowIfCancellationRequested();
                lock (_lock)
                {
                    if (_releaseFramesRemaining == 0 && !_wasTouching)
                    {
                        return;
                    }
                }

                await Task.Delay(8, ct);
                waitedMs += 8;
            }
        }

        public static async Task TapAsync(float x, float y, int downMs, int postMs, CancellationToken ct)
        {
            Press(x, y);
            try
            {
                await WaitFramesAndDelayAsync(2, downMs, ct);
            }
            finally
            {
                Release();
            }

            await WaitReleaseConsumedAsync(postMs, ct);
        }

        public static async Task StrokeAsync(float x0, float y0, float x1, float y1, int downMs, int moveMs, int postMs, CancellationToken ct)
        {
            Press(x0, y0);
            try
            {
                await WaitFramesAndDelayAsync(2, downMs, ct);

                float dist = MathF.Sqrt((x1 - x0) * (x1 - x0) + (y1 - y0) * (y1 - y0));
                int steps = Math.Clamp((int)MathF.Ceiling(dist / 24f), 1, 16);
                int stepDelay = Math.Max(8, moveMs / steps);

                for (int i = 1; i <= steps; i++)
                {
                    float t = (float)i / steps;
                    Move(x0 + (x1 - x0) * t, y0 + (y1 - y0) * t);
                    await WaitFramesAndDelayAsync(1, stepDelay, ct);
                }

                // Hold briefly on the final endpoint so the game registers the last pixel cleanly.
                await WaitFramesAndDelayAsync(2, Math.Max(16, downMs / 2), ct);
            }
            finally
            {
                Release();
            }

            await WaitReleaseConsumedAsync(postMs, ct);
        }
    }
}
