using System.Numerics;

namespace SourceFormats.Models;

/// <summary>One shape a face can take: a flex, and between which of its weights it shows (0 up to 1, on, and off again).</summary>
public readonly record struct FaceShape(int Flex, Vector4 Ramp)
{
    /// <summary>Most: as strong as the flex. Eyelids have several shapes, each at another height.</summary>
    public bool Plain => Ramp.X == 0 && Ramp.Y == 1 && Ramp.Z >= 1;

    public string Name(StudioModel model)
    {
        var name = Flex >= 0 && Flex < model.FlexDescriptors.Count ? model.FlexDescriptors[Flex] : $"flex{Flex}";
        return Plain ? name : FormattableString.Invariant($"{name} [{Ramp.X} {Ramp.Y} {Ramp.Z} {Ramp.W}]");
    }

    public float Weight(float w) => w <= Ramp.X || w >= Ramp.W ? 0 : w < Ramp.Y ? (w - Ramp.X) / (Ramp.Y - Ramp.X) : w > Ramp.Z ? (Ramp.W - w) / (Ramp.W - Ramp.Z) : 1;
}

/// <summary>From the sliders of a face to its shapes: CStudioHdr::RunFlexRules, and the lids over eyes that look straight ahead.</summary>
public sealed class FaceRig
{
    readonly StudioModel model;
    readonly IReadOnlyList<StudioFlexRule> rules;
    readonly StudioEyeball[] eyes;
    readonly Dictionary<string, int> sliders = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<FaceShape> Shapes { get; }
    public IReadOnlyList<StudioFlexController> Sliders => model.FlexControllers;

    public FaceRig(StudioModel model)
    {
        this.model = model;
        rules = model.FlexRules;
        for (var i = 0; i < model.FlexControllers.Count; i++) sliders.TryAdd(model.FlexControllers[i].Name, i);
        var all = model.BodyParts.SelectMany(p => p.Models).ToList();
        eyes = [.. all.SelectMany(m => m.Eyeballs).Where(e => !e.NoLids && e.Radius > 0).DistinctBy(e => (e.UpperLid, e.LowerLid))];
        Shapes = [.. all.SelectMany(m => m.Meshes).SelectMany(m => m.Flexes).SelectMany(f => f.FlexPair != 0 ? new FaceShape[] { new(f.FlexDesc, f.Targets), new(f.FlexPair, f.Targets) } : [new(f.FlexDesc, f.Targets)]).Distinct()];
    }

    public string NameOf(int shape) => Shapes[shape].Name(model);

    /// <summary>-1 = this face hasn't got it.</summary>
    public int Slider(string name) => sliders.GetValueOrDefault(name, -1);

    /// <summary>Weights of <see cref="Shapes"/>, 0 to 1, for these positions of <see cref="Sliders"/>.</summary>
    public float[] Weights(ReadOnlySpan<float> at)
    {
        var flex = Flexes(at);
        foreach (var e in eyes)
        {
            Lid(e.UpperLid, e.UpperFlexes, e.UpperTargets, e.Radius);
            Lid(e.LowerLid, e.LowerFlexes, e.LowerTargets, e.Radius);
        }
        var weights = new float[Shapes.Count];
        for (var i = 0; i < weights.Length; i++) weights[i] = Shapes[i].Flex >= 0 && Shapes[i].Flex < flex.Length ? Shapes[i].Weight(flex[Shapes[i].Flex]) : 0;
        return weights;

        // R_StudioEyelidFACS: the height of the lid on the ball, from how much it is raised, neutral and lowered.
        void Lid(int into, int[] from, Vector3 targets, float radius)
        {
            if (into < 0 || into >= flex.Length || from.Length < 3) return;
            float angle = 0;
            for (var k = 0; k < 3; k++) if (from[k] >= 0 && from[k] < flex.Length) angle += flex[from[k]] * MathF.Asin(Math.Clamp(targets[k] / radius, -1, 1));
            flex[into] = MathF.Sin(angle) * radius;
        }
    }

    float[] Flexes(ReadOnlySpan<float> at)
    {
        var flex = new float[model.FlexDescriptors.Count];
        Span<float> stack = stackalloc float[32]; // STUDIO_FLEX_STACK
        foreach (var rule in rules)
        {
            if (rule.Flex < 0 || rule.Flex >= flex.Length) continue;
            stack.Clear();
            var k = 0;
            foreach (var op in rule.Ops)
            {
                var n = op.Operand;
                float Slider(ReadOnlySpan<float> at) => n >= 0 && n < at.Length ? at[n] : 0;
                static float Share(float v, float from, float to) => Math.Clamp((v - from) / (to - from), 0, 1);
                if (k > 31 && op.Op is 1 or 2 or 3 or 15 or 16 || k < 2 && op.Op is 4 or 5 or 6 or 7 or 13 or 14 || k < 1 && op.Op == 8) continue;
                switch (op.Op)
                {
                    case 1: stack[k++] = op.Value; break;
                    case 2: stack[k++] = Slider(at); break;
                    case 3: stack[k++] = n >= 0 && n < flex.Length ? flex[n] : 0; break;
                    case 4: stack[k - 2] += stack[k - 1]; k--; break;
                    case 5: stack[k - 2] -= stack[k - 1]; k--; break;
                    case 6: stack[k - 2] *= stack[k - 1]; k--; break;
                    case 7: stack[k - 2] = stack[k - 1] > 0.0001f ? stack[k - 2] / stack[k - 1] : 0; k--; break;
                    case 8: stack[k - 1] = -stack[k - 1]; break;
                    case 13: stack[k - 2] = MathF.Max(stack[k - 2], stack[k - 1]); k--; break;
                    case 14: stack[k - 2] = MathF.Min(stack[k - 2], stack[k - 1]); k--; break;
                    case 15: stack[k++] = 1 - Share(Slider(at), -1, 0); break;
                    case 16: stack[k++] = Share(Slider(at), 0, 1); break;
                    case 17 when k >= 5:
                        var which = (int)stack[k - 1];
                        stack[k - 5] = new FaceShape(0, new(stack[k - 5], stack[k - 4], stack[k - 3], stack[k - 2])).Weight(which >= 0 && which < at.Length ? at[which] : 0) * Slider(at);
                        k -= 4;
                        break;
                    case 18 when n > 0 && k >= n: // all of them together
                        for (var i = k - n + 1; i < k; i++) stack[k - n] *= stack[i];
                        k -= n - 1;
                        break;
                    case 19 when n > 0 && k >= n + 1: // these push the one below them aside
                        var over = 1f;
                        for (var i = k - n; i < k; i++) over *= stack[i];
                        stack[k - n - 1] *= 1 - over;
                        k -= n;
                        break;
                    case 20 or 21 when k >= 3:
                        float Of(ReadOnlySpan<float> at, int slider, float low) => slider >= 0 && slider < at.Length && model.FlexControllers[slider] is { } c && c.Max > c.Min ? low + (1 - low) * Share(at[slider], c.Min, c.Max) : 0;
                        float vertical = Of(at, n, 0), close = Of(at, (int)stack[k - 1], 0), up = Of(at, (int)stack[k - 3], -1);
                        stack[k - 3] = op.Op == 20 ? (1 - MathF.Max(0, up)) * (1 - vertical) * close : (1 + MathF.Min(0, up)) * vertical * close;
                        k -= 2;
                        break;
                }
            }
            flex[rule.Flex] = stack[0];
        }
        return flex;
    }
}
