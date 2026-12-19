using System.Numerics;
using Vortice;

namespace GlassDock;

/// <summary>A float that glides toward a target, framerate-independent.</summary>
internal struct Smooth
{
    public float Value;
    public float Target;
    public float Speed;

    public Smooth(float value, float speed = 14f)
    {
        Value = Target = value;
        Speed = speed;
    }

    public void Snap(float v) => Value = Target = v;

    /// <summary>Advances by <paramref name="dt"/> seconds. Returns true while still moving.</summary>
    public bool Step(float dt)
    {
        float diff = Target - Value;
        if (MathF.Abs(diff) < 0.0005f)
        {
            Value = Target;
            return false;
        }
        Value += diff * (1f - MathF.Exp(-dt * Speed));
        return true;
    }

    public static implicit operator float(Smooth s) => s.Value;
}

/// <summary>A float with a little spring overshoot, for lively motion (dock magnification, popping in).</summary>
internal struct Spring
{
    public float Value;
    public float Velocity;
    public float Target;
    public float Stiffness;
    public float Damping;

    public Spring(float value, float stiffness = 320f, float damping = 24f)
    {
        Value = Target = value;
        Velocity = 0;
        Stiffness = stiffness;
        Damping = damping;
    }

    public void Snap(float v) { Value = Target = v; Velocity = 0; }

    public bool Step(float dt)
    {
        dt = MathF.Min(dt, 1f / 30f);
        float force = (Target - Value) * Stiffness - Velocity * Damping;
        Velocity += force * dt;
        Value += Velocity * dt;
        if (MathF.Abs(Target - Value) < 0.0005f && MathF.Abs(Velocity) < 0.002f)
        {
            Value = Target;
            Velocity = 0;
            return false;
        }
        return true;
    }

    public static implicit operator float(Spring s) => s.Value;
}

/// <summary>A rectangle in floats (DIPs unless noted).</summary>
internal readonly record struct RectF(float X, float Y, float W, float H)
{
    public float Right => X + W;
    public float Bottom => Y + H;
    public float CenterX => X + W / 2;
    public float CenterY => Y + H / 2;
    public Vector2 Center => new(CenterX, CenterY);
    public bool Contains(Vector2 p) => p.X >= X && p.X < Right && p.Y >= Y && p.Y < Bottom;
    public RectF Inflate(float d) => new(X - d, Y - d, W + 2 * d, H + 2 * d);
    public RectF Inflate(float dx, float dy) => new(X - dx, Y - dy, W + 2 * dx, H + 2 * dy);
    public RectF Offset(float dx, float dy) => new(X + dx, Y + dy, W, H);
    public RawRectF Raw => new(X, Y, X + W, Y + H);
    public static RectF FromCenter(float cx, float cy, float w, float h) => new(cx - w / 2, cy - h / 2, w, h);
}
