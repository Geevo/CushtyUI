using CushtyUI.Compositing;
using CushtyUI.Scene;

namespace CushtyUI.Graphics;

// Targets live on one renderer only. A capture can draw the same scene on a second device.
internal sealed class SurfaceCache<T>(Func<T> make) : IDisposable where T : SurfaceTarget
{
    private readonly Dictionary<SurfaceContent, T> _targets = [];
    private readonly List<T> _ordered = [];

    public int Count => _ordered.Count;
    public T this[int surface] => _ordered[surface - 1];

    // True if any pixels might have changed even though the image quads themselves stayed the same.
    public bool Update(List<SurfaceDraw>? draws)
    {
        bool changed = false;
        _ordered.Clear();
        if (draws != null)
        {
            foreach (SurfaceDraw draw in draws)
            {
                SurfaceContent content = draw.Content;
                if (_targets.TryGetValue(content, out T? target) && !target.Fits(draw))
                {
                    _targets.Remove(content);
                    target.Dispose();
                    target = null;
                }

                if (target == null)
                {
                    target = make();
                    _targets.Add(content, target);
                }

                target.Visible = true;
                _ordered.Add(target);
                changed |= target.Update(draw);
            }
        }

        foreach ((SurfaceContent content, T target) in _targets)
        {
            if (!target.Visible)
            {
                _targets.Remove(content);
                target.Dispose();
                changed = true;
            }

            target.Visible = false;
        }

        return changed;
    }

    public void Dispose()
    {
        foreach (T target in _targets.Values)
        {
            target.Dispose();
        }

        _targets.Clear();
        _ordered.Clear();
    }
}

internal abstract class SurfaceTarget : IDisposable
{
    private object? _state;
    private int _width, _height, _quad;
    private float _scale;
    private bool _animated;
    protected IGpuSurface Drawing { get; private set; } = null!;
    public bool Visible { get; set; }

    public bool Fits(in SurfaceDraw draw) => draw.Width == _width && draw.Height == _height && draw.Scale == _scale;

    public bool Update(in SurfaceDraw draw)
    {
        if (Drawing == null)
        {
            Drawing = draw.Content.Create()
                ?? throw new InvalidOperationException("A GPU surface factory returned null.");
            _width = draw.Width;
            _height = draw.Height;
            _scale = draw.Scale;
            Create((uint)_width, (uint)_height);
        }
        else if (!draw.Content.Animate && !_animated && ReferenceEquals(_state, draw.Content.State))
        {
            // Two cached surfaces of the same size can trade places without changing the quads' bytes.
            bool moved = draw.Quad != _quad;
            _quad = draw.Quad;
            return moved;
        }

        _quad = draw.Quad;
        _state = draw.Content.State;
        _animated = draw.Content.Animate;
        Draw(draw);
        return true;
    }

    protected abstract void Create(uint width, uint height);
    protected abstract void Draw(in SurfaceDraw draw);
    public abstract void Dispose();
}
