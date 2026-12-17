using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace BasaltLauncher
{
    internal interface ICardLightTarget
    {
        CardEdgeLight Edge { get; }
    }

    // Child windows (labels, buttons, edit fields) receive their own mouse
    // messages. Observe them once on the UI thread without taking capture.
    internal sealed class CardPointer : IMessageFilter, IDisposable
    {
        private Control current;
        private IntPtr lastWindow;

        internal CardPointer() { Application.AddMessageFilter(this); }

        public bool PreFilterMessage(ref Message message)
        {
            const int MouseMove = 0x0200, MouseLeave = 0x02A3, NcMouseMove = 0x00A0;
            if (message.Msg == MouseMove)
            {
                lastWindow = message.HWnd;
                Control source = Control.FromHandle(lastWindow);
                Control target = source ?? Control.FromChildHandle(lastWindow);
                while (target != null && !(target is ICardLightTarget)) target = target.Parent;
                Control card = target;
                Point point = Point.Empty;
                if (card != null)
                {
                    // WM_MOUSEMOVE carries signed client coordinates, even while dragging.
                    int xy = unchecked((int)message.LParam.ToInt64());
                    point = new Point((short)xy, (short)(xy >> 16));
                    if (source != card)
                        point = card.PointToClient(source == null ? Control.MousePosition : source.PointToScreen(point));
                }
                Track(card != null && card.ClientRectangle.Contains(point) ? card : null, point);
            }
            else if (message.Msg == NcMouseMove || (message.Msg == MouseLeave && message.HWnd == lastWindow))
                Track(null, Point.Empty);
            return false;
        }

        internal void Track(Control card, Point point)
        {
            if (current != card)
            {
                if (current != null)
                {
                    current.VisibleChanged -= LeaveCard;
                    current.HandleDestroyed -= LeaveCard;
                    ((ICardLightTarget)current).Edge.Hide(current);
                }
                current = card;
                if (card != null)
                {
                    card.VisibleChanged += LeaveCard;
                    card.HandleDestroyed += LeaveCard;
                }
            }
            if (card != null) ((ICardLightTarget)card).Edge.Move(card, point);
        }

        private void LeaveCard(object sender, EventArgs e) { Track(null, Point.Empty); }

        public void Dispose()
        {
            Application.RemoveMessageFilter(this);
            Track(null, Point.Empty);
        }
    }

    internal sealed class CardEdgeLight
    {
        private Point center;
        private int radius;
        private int depth;
        private float scale;
        private float strength;
        private bool tracking;

        internal void Move(Control card, Point point)
        {
            float zoom = UiScale.For(card);
            int reach = Math.Max(1, Math.Min((int)(85 * zoom), card.Width / 3));
            int height = Math.Max(1, Math.Min((int)(54 * zoom), card.Height));
            if (tracking && point == center && radius == reach && depth == height) return;
            InvalidateSpot(card);
            center = point;
            radius = reach;
            depth = height;
            scale = zoom;
            if (!tracking)
            {
                tracking = true;
                Fade(card, 1f, UiMotion.HoverInMs);
            }
            InvalidateSpot(card);
        }

        internal void Hide(Control card)
        {
            tracking = false;
            if (card.Disposing || !card.IsHandleCreated || !card.Visible)
            {
                UiMotion.Stop(card, "edge-light");
                strength = 0;
                return;
            }
            Fade(card, 0f, UiMotion.HoverOutMs);
        }

        private void Fade(Control card, float target, int duration)
        {
            UiMotion.Animate(card, "edge-light", strength, target, duration, delegate(float value)
            {
                strength = value;
                InvalidateSpot(card);
            });
        }

        private Rectangle Area
        {
            get { return new Rectangle(center.X - radius, center.Y - depth, radius * 2, depth * 2); }
        }

        // Only the outline responds. Moving through the center of a large
        // card should not repaint the readings or charts underneath.
        private void InvalidateSpot(Control card)
        {
            Rectangle area = Rectangle.Intersect(card.ClientRectangle, Area);
            if (area.Width <= 0 || area.Height <= 0) return;
            var panel = card as CardPanel;
            int pad = (panel != null ? panel.Radius : (int)Math.Ceiling(9 * scale)) + 3;
            Rectangle inner = card.ClientRectangle;
            inner.Inflate(-pad, -pad);
            if (inner.Contains(area)) return;
            using (var dirty = new Region(area))
            {
                if (inner.Width > 0 && inner.Height > 0) dirty.Exclude(inner);
                card.Invalidate(dirty, false);
            }
        }

        internal void Paint(Graphics g, GraphicsPath outline, Rectangle clip)
        {
            if (strength <= 0f || radius <= 0 || !clip.IntersectsWith(Area)) return;
            Color hue = UiTheme.IsLight ? Color.FromArgb(93, 118, 144) : Color.FromArgb(244, 202, 154);
            GraphicsState state = g.Save();
            try
            {
                using (var spot = new GraphicsPath())
                {
                    spot.AddEllipse(Area);
                    g.SetClip(spot, CombineMode.Intersect);
                    using (var light = new PathGradientBrush(spot))
                    {
                        light.SurroundColors = new[] { Color.FromArgb(0, hue) };
                        light.CenterColor = Color.FromArgb((int)(strength * 125), hue);
                        using (var rim = new Pen(light, Math.Max(1.25f, 1.45f * scale)))
                            g.DrawPath(rim, outline);
                    }
                }
            }
            finally { g.Restore(state); }
        }
    }
}
