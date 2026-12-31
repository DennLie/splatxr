using System;
using UnityEngine;

namespace SplatXR.GameInput
{
    /// <summary>Edit upright scan props in world metres. Advance on one input thread.</summary>
    public sealed class ScanPropPlacement
    {
        public enum Change { None, Grabbed, Released, Lost, Missed, Blocked, Confirmed, Cancelled, Ready }

        public readonly struct Item
        {
            public readonly Vector3 Foot;
            public readonly float Radius, Height, Yaw;
            public Item(Vector3 foot, float radius, float height, float yaw = 0f)
            {
                Foot = foot;
                Radius = radius;
                Height = height;
                yaw %= 360f;
                Yaw = yaw < -180f ? yaw + 360f : yaw >= 180f ? yaw - 360f : yaw;
            }

            public Vector3 Center => Foot + Vector3.up * (.5f * Height);
            public Quaternion Rotation
            {
                get
                {
                    double half = Yaw * (Math.PI / 360.0);
                    return new Quaternion(0, (float)Math.Sin(half), 0, (float)Math.Cos(half));
                }
            }

            internal bool Valid => Radius > 0 && Height > 0 && float.IsFinite(Yaw) &&
                float.IsFinite(Radius * Radius + Height * Height + Foot.sqrMagnitude);
        }

        // Use default for a disconnected controller. Clip is the first opaque room
        // hit in world metres. Supply infinity if the host has no room geometry.
        public readonly struct Hand
        {
            public const int Confirm = 1, Cancel = 2;
            public readonly ulong Device;
            public readonly Ray Aim;
            public readonly float Grip, Trigger, Clip;
            public readonly Vector2 Stick;
            public readonly int Buttons;
            public readonly bool Connected, Tracked;

            public Hand(ulong device, Ray aim, float grip, Vector2 stick = default, float trigger = 0,
                int buttons = 0, bool tracked = true, float clip = float.PositiveInfinity)
            {
                Connected = true;
                Tracked = tracked;
                Device = device;
                Aim = aim;
                Grip = grip;
                Trigger = trigger;
                Stick = stick;
                Buttons = buttons;
                Clip = clip;
            }
        }

        private struct Latch
        {
            private ulong device;
            private bool neutral, buttonsReleased;
            internal bool Down, Key;

            internal bool Read(in Hand h, bool valid)
            {
                if (!valid || device != h.Device) this = default;
                if (!valid) return false;
                device = h.Device;
                Key = buttonsReleased && h.Buttons != 0;
                buttonsReleased = h.Buttons == 0;
                if (h.Grip <= .32f) Down = false;
                if (Rest(h) && buttonsReleased) neutral = true;
                if (!neutral || h.Grip < .68f) return false;
                neutral = false;
                return Down = buttonsReleased && h.Stick.sqrMagnitude <= .18f * .18f;
            }
        }

        private readonly Item[] items;
        private Item saved;
        private Latch l, r;
        private bool timed, armed, buttonsReleased;
        private double previous;
        private ulong owner;
        private Ray heldAim;
        private Vector3 offset;
        private float depth, height;
        private int side;
        public int Count { get; private set; }
        public int Selected { get; private set; } = -1;
        public bool Held => side != 0;
        public bool RightHeld => side == 2;
        public bool HeightLocked { get; private set; }
        public bool Editing => Selected >= 0;
        public bool Draining { get; private set; }

        public ScanPropPlacement(int capacity)
        {
            if (capacity < 1 || capacity > 255) throw new ArgumentOutOfRangeException(nameof(capacity));
            items = new Item[capacity];
        }

        public bool TryGet(int slot, out Item item)
        {
            item = (uint)slot < items.Length ? items[slot] : default;
            return item.Radius > 0;
        }

        // Slots stay stable across removals. Only one pose is provisional.
        public bool TrySet(int slot, in Item item)
        {
            if (Editing || Draining || (uint)slot >= items.Length || !item.Valid ||
                !ClearPath(slot, item.Foot, item.Foot, item.Radius)) return false;
            if (items[slot].Radius == 0) ++Count;
            items[slot] = item;
            return true;
        }

        public bool Remove(int slot)
        {
            if (Editing || Draining || !TryGet(slot, out _)) return false;
            items[slot] = default;
            --Count;
            return true;
        }

        // Start a new item, or recall a distant one. Cancel restores the old slot.
        public bool TryPreview(int slot, in Item item, Vector3 eye)
        {
            if (!InRange(item, eye)) return false;
            TryGet(slot, out Item prior);
            if (!TrySet(slot, item)) return false;
            saved = prior;
            Selected = slot;
            ResetInput();
            return true;
        }

        public bool Cancel()
        {
            if (!Editing) return false;
            if (saved.Radius == 0) --Count;
            items[Selected] = saved;
            Finish();
            return true;
        }

        private void Finish()
        {
            saved = default;
            Selected = -1;
            Draining = true;
            ResetInput();
        }

        private void ResetInput()
        {
            l = r = default;
            timed = armed = buttonsReleased = HeightLocked = false;
            side = 0;
        }

        private static bool Valid(Ray ray) => float.IsFinite(ray.origin.sqrMagnitude) &&
            Math.Abs(ray.direction.sqrMagnitude - 1f) < .001f;

        public bool TryHit(Ray ray, out int slot, out Vector3 point, float clip = float.PositiveInfinity)
        {
            slot = -1;
            point = default;
            if (!Valid(ray) || !(clip >= 0)) return false;
            double best = clip;
            for (int i = 0; i < items.Length; ++i)
            {
                ref readonly var item = ref items[i];
                if (item.Radius == 0 || !Hit(item, ray, out double t) ||
                    t > best || (slot >= 0 && t == best)) continue;
                slot = i;
                best = t;
            }
            if (slot < 0) return false;
            point = ray.GetPoint((float)best);
            return true;
        }

        // Intersect an upright finite cylinder, including both caps.
        private static bool Hit(in Item item, Ray ray, out double enter)
        {
            var d = ray.direction;
            var p = ray.origin - item.Foot;
            double a = (double)d.x * d.x + (double)d.z * d.z;
            double b = (double)d.x * p.x + (double)d.z * p.z;
            double c = (double)p.x * p.x + (double)p.z * p.z - (double)item.Radius * item.Radius;
            enter = 0;
            double leave = double.PositiveInfinity;
            if (a > 0)
            {
                double h = b * b - a * c;
                if (h < 0) return false;
                double root = Math.Sqrt(h);
                enter = Math.Max(0, (-b - root) / a);
                leave = (-b + root) / a;
            }
            else if (c > 0) return false;
            if (d.y != 0)
            {
                double u = -(double)p.y / d.y, v = ((double)item.Height - p.y) / d.y;
                enter = Math.Max(enter, Math.Min(u, v));
                leave = Math.Min(leave, Math.Max(u, v));
            }
            else if (p.y < 0 || p.y > item.Height) return false;
            return enter <= leave;
        }

        // Keep footprints disjoint at every point of the step, even for
        // small items crossed between two input observations.
        private bool ClearPath(int slot, Vector3 from, Vector3 to, float radius)
        {
            double x = (double)to.x - from.x, z = (double)to.z - from.z, length = x * x + z * z;
            for (int i = 0; i < items.Length; ++i)
            {
                ref readonly var b = ref items[i];
                if (i == slot || b.Radius == 0) continue;
                double dx = (double)b.Foot.x - from.x, dz = (double)b.Foot.z - from.z;
                double t = length == 0 ? 0 : Math.Max(0, Math.Min(1, (x * dx + z * dz) / length));
                dx -= t * x;
                dz -= t * z;
                double gap = (double)radius + b.Radius;
                if (dx * dx + dz * dz < gap * gap) return false;
            }
            return true;
        }

        private static bool InRange(in Item item, Vector3 eye)
        {
            var p = item.Foot - eye;
            float length = p.x * p.x + p.z * p.z;
            float near = item.Radius + .65f;
            return length >= near * near - .00001f && length <= 16.00001f &&
                p.y >= -1.90001f && p.y <= .20001f;
        }

        private static bool Rest(in Hand h) => !h.Connected || (h.Grip >= 0 && h.Grip <= .32f &&
            h.Trigger >= 0 && h.Trigger <= .08f && h.Stick.sqrMagnitude <= .18f * .18f);
        private static bool Usable(in Hand h, Vector3 eye) => h.Connected && h.Tracked && (uint)h.Buttons <= 3 &&
            h.Grip >= 0 && h.Grip <= 1.01f && h.Trigger >= 0 && h.Trigger <= 1.01f &&
            Math.Abs(h.Stick.x) <= 1.01f && Math.Abs(h.Stick.y) <= 1.01f && h.Clip >= 0 &&
            Valid(h.Aim) && (h.Aim.origin - eye).sqrMagnitude <= 2.25f;

        private Change Lose()
        {
            bool lost = Held;
            ResetInput();
            return lost ? Change.Lost : Change.None;
        }

        private int Target(in Hand h, Vector3 eye, out float distance)
        {
            distance = float.PositiveInfinity;
            if (!TryHit(h.Aim, out int i, out var point, h.Clip) ||
                (Editing && Selected != i) || !InRange(items[i], eye)) return -1;
            distance = (point - h.Aim.origin).sqrMagnitude;
            return i;
        }

        /// <summary>
        /// Feed raw controller levels in placement mode only. Suspend other
        /// actions until Ready. A lost grip leaves the preview at its last pose.
        /// </summary>
        public Change Step(double now, bool headTracked, Vector3 eye, in Hand left, in Hand right)
        {
            double elapsed = timed ? now - previous : 0;
            if (!headTracked || !float.IsFinite(eye.sqrMagnitude) || !(now >= 0 && now < double.MaxValue) ||
                elapsed < 0 || elapsed > .10) return Lose();
            previous = now;
            timed = true;
            bool validL = Usable(left, eye), validR = Usable(right, eye);
            bool rest = Rest(left) && Rest(right);
            int buttons = left.Buttons | right.Buttons;
            if (!armed)
            {
                if ((!validL && !validR) || !rest || buttons != 0) return Change.None;
                armed = true;
            }
            bool lg = l.Read(left, validL), rg = r.Read(right, validR);
            bool press = buttonsReleased && (l.Key || r.Key);
            buttonsReleased = buttons == 0;
            if (Draining)
            {
                Draining = false;
                return Change.Ready;
            }
            if (press && buttons == Hand.Cancel && Cancel()) return Change.Cancelled;
            var hand = RightHeld ? right : left;
            if (Held && (!(RightHeld ? validR : validL) || owner != hand.Device ||
                !InRange(items[Selected], eye) || (heldAim.origin - hand.Aim.origin).sqrMagnitude > .09f ||
                Vector3.Dot(heldAim.direction, hand.Aim.direction) < .8f)) return Lose();
            if (Editing && press && buttons == Hand.Confirm)
            {
                if (!rest || Held || !InRange(items[Selected], eye)) return Change.Blocked;
                Finish();
                return Change.Confirmed;
            }
            if (lg || rg)
            {
                float dl = float.PositiveInfinity, dr = dl;
                int a = lg ? Target(left, eye, out dl) : -1;
                int b = rg ? Target(right, eye, out dr) : -1;
                if (a >= 0 || b >= 0)
                {
                    bool useLeft = dl < dr;
                    Grab(useLeft ? a : b, useLeft ? 1 : 2, useLeft ? left : right);
                    return Change.Grabbed;
                }
            }
            if (!Held) return lg || rg ? Change.Missed : Change.None;
            if (!(RightHeld ? r.Down : l.Down))
            {
                side = 0;
                HeightLocked = false;
                return Change.Released;
            }
            Move(hand, eye, (float)Math.Min(.05, elapsed));
            return Change.None;
        }

        private void Grab(int slot, int which, in Hand hand)
        {
            if (!Editing) saved = items[slot];
            Selected = slot;
            owner = hand.Device;
            side = which;
            heldAim = hand.Aim;
            var item = items[slot];
            depth = Math.Max(.04f, Vector3.Dot(item.Center - heldAim.origin, heldAim.direction));
            offset = item.Foot - heldAim.GetPoint(depth);
            HeightLocked = false;
            height = item.Foot.y;
            float best = float.PositiveInfinity;
            for (int i = 0; i < items.Length; ++i)
            {
                if (i == slot || items[i].Radius == 0) continue;
                var d = items[i].Foot - item.Foot;
                float squared = d.x * d.x + d.z * d.z;
                if (squared >= best) continue;
                best = squared;
                height = items[i].Foot.y;
            }
        }

        private static float Axis(float a)
        {
            float t = Mathf.Clamp01((Math.Abs(a) - .18f) / .82f);
            return a < 0 ? -t * t : t * t;
        }

        private void Move(in Hand hand, Vector3 eye, float dt)
        {
            var item = items[Selected];
            heldAim = hand.Aim;
            float next = Mathf.Clamp(depth + Axis(hand.Stick.y) * .95f * dt, .04f, 5.75f);
            var target = heldAim.GetPoint(next) + offset;
            var radial = target - eye;
            radial.y = 0;
            float size = radial.magnitude, near = .65f + item.Radius;
            if (size >= near && size <= 4f) depth = next;
            else
            {
                if (size < .00001f)
                {
                    radial = item.Foot - eye;
                    radial.y = 0;
                    size = radial.magnitude;
                }
                float y = target.y;
                target = eye + radial * (Mathf.Clamp(size, near, 4f) / size);
                target.y = y;
            }
            HeightLocked = hand.Trigger >= (HeightLocked ? .35f : .65f) &&
                height >= eye.y - 1.90f && height <= eye.y + .20f;
            target.y = HeightLocked ? height : Mathf.Clamp(target.y, eye.y - 1.90f, eye.y + .20f);
            var delta = target - item.Foot;
            float length = delta.magnitude;
            float f = length > .00035f ? Math.Min(2.4f * dt / length, 1f - (float)Math.Exp(-dt / .035f)) : 0;
            var foot = item.Foot + delta * f;
            // Project the whole step onto the safe side of the near tangent.
            // A chord between two valid points on the ring can cut across it.
            var outward = item.Foot - eye;
            outward.y = 0;
            outward = outward.normalized;
            float inward = near - Vector3.Dot(foot - eye, outward);
            if (inward > 0) foot += outward * inward;
            if (!ClearPath(Selected, item.Foot, foot, item.Radius))
            {
                float lo = 0, hi = f;
                for (int i = 0; i < 10; ++i)
                {
                    float mid = (lo + hi) * .5f;
                    if (ClearPath(Selected, item.Foot, item.Foot + delta * mid, item.Radius)) lo = mid;
                    else hi = mid;
                }
                foot = item.Foot + delta * lo;
                // Stop accumulating stick travel behind a blocked object.
                if (Math.Abs(hand.Stick.y) > .18f)
                    depth = Mathf.Clamp(Vector3.Dot(foot - offset - heldAim.origin, heldAim.direction), .04f, 5.75f);
            }
            if (HeightLocked && Math.Abs(foot.y - height) < .001f)
            {
                var snapped = new Vector3(foot.x, height, foot.z);
                if ((snapped - item.Foot).sqrMagnitude <= 2.4f * 2.4f * dt * dt) foot = snapped;
            }
            var update = new Item(foot, item.Radius, item.Height, item.Yaw + Axis(hand.Stick.x) * 105f * dt);
            if (InRange(update, eye)) items[Selected] = update;
        }
    }
}
