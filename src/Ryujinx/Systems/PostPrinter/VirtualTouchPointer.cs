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
        private static float _x;
        private static float _y;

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
            }
        }

        public static void EndSession()
        {
            lock (_lock)
            {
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
            float x;
            float y;

            lock (_lock)
            {
                active = _active;
                touching = _touching;
                wasTouching = _wasTouching;
                x = _x;
                y = _y;

                if (!active && !wasTouching)
                {
                    return false;
                }

                _wasTouching = active && touching;
            }

            if (active && touching)
            {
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

            if (wasTouching)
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

            // Active session, finger currently lifted.
            touchscreen.Update();
            return true;
        }

        public static async Task TapAsync(float x, float y, int downMs, int postMs, CancellationToken ct)
        {
            Press(x, y);
            try
            {
                await Task.Delay(downMs, ct);
            }
            finally
            {
                Release();
            }

            if (postMs > 0)
            {
                await Task.Delay(postMs, ct);
            }
        }

        public static async Task StrokeAsync(float x0, float y0, float x1, float y1, int downMs, int moveMs, int postMs, CancellationToken ct)
        {
            Press(x0, y0);
            try
            {
                await Task.Delay(downMs, ct);

                float dist = MathF.Sqrt((x1 - x0) * (x1 - x0) + (y1 - y0) * (y1 - y0));
                int steps = Math.Clamp((int)MathF.Ceiling(dist / 24f), 1, 16);
                int stepDelay = Math.Max(8, moveMs / steps);

                for (int i = 1; i <= steps; i++)
                {
                    float t = (float)i / steps;
                    Move(x0 + (x1 - x0) * t, y0 + (y1 - y0) * t);
                    await Task.Delay(stepDelay, ct);
                }

                // Hold briefly on the final endpoint so the game registers the last pixel cleanly.
                await Task.Delay(Math.Max(16, downMs / 2), ct);
            }
            finally
            {
                Release();
            }

            if (postMs > 0)
            {
                await Task.Delay(postMs, ct);
            }
        }
    }
}
