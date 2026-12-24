using System.Diagnostics;

namespace CushtyUI.Graphics.Metal;

/// <summary>
/// What a program draws: the quads, the glass's blur, a layer's area cleared, or a quad's shape cleared out of what's
/// drawn (the quads' shaders, blended to clear: a web page after the first, out of the layer over the pages).
/// </summary>
internal enum Shader : byte { Quad, Blur, Clear, Erase }

/// <summary>
/// A Metal device and what every renderer on it shares: the shaders, compiled from their MSL as the device is made
/// (the system keeps what it compiled, so a later start finds them ready), the pipelines made from them, the samplers
/// and the command queues closed renderers gave back. All of it may be used from any thread.
/// </summary>
internal sealed unsafe class Gpu
{
    private const int Formats = 3;

    private static readonly Lock SharedLock = new();
    private static Gpu? s_shared;

    private readonly Lock _lock = new();
    private readonly nint[] _vertex = new nint[3];
    private readonly nint[] _fragment = new nint[3];
    private readonly nint[] _pipelines = new nint[4 * Formats];
    private readonly Stack<nint> _freeQueues = new();

    public nint Device;
    public required string Name;
    public nint NearestSampler, LinearSampler;
    public int QueuesMade;

    /// <summary>A command buffer failed on it as a lost device's do: the next renderer makes a new one.</summary>
    public volatile bool IsLost;

    /// <summary>The device every renderer shares, made the first time one is asked for.</summary>
    public static Gpu Take()
    {
        lock (SharedLock)
        {
            if (s_shared is { IsLost: false } shared)
            {
                return shared;
            }

            s_shared = Make();
            return s_shared;
        }
    }

    private static Gpu Make()
    {
        if (Environment.GetEnvironmentVariable("CUSHTY_TEST_METAL_FAILS") == "device")
        {
            throw new InvalidOperationException("CUSHTY_TEST_METAL_FAILS=device");
        }

        ObjC.Load();
        nint device = LowPower();
        if (device == 0)
        {
            device = ObjC.CreateSystemDefaultDevice();
        }

        if (device == 0)
        {
            // A Mac with no display attached has no default; any device it has draws.
            nint all = ObjC.CopyAllDevices();
            if (all != 0 && ObjC.Send(all, Sel.Count) > 0)
            {
                device = ObjC.Retain(ObjC.Send(all, Sel.ObjectAtIndex, 0));
            }

            ObjC.Release(ref all);
        }

        if (device == 0)
        {
            throw new InvalidOperationException("Metal has no device on this system.");
        }

        var gpu = new Gpu { Device = device, Name = ObjC.Text(ObjC.Send(device, Sel.Name)) };
        nint pool = ObjC.PoolPush();
        try
        {
            gpu.NearestSampler = gpu.MakeSampler(Mtl.FilterNearest);
            gpu.LinearSampler = gpu.MakeSampler(Mtl.FilterLinear);
            gpu.Compile();
        }
        finally
        {
            ObjC.PoolPop(pool);
        }

        return gpu;
    }

    // A Mac with two GPUs (an Intel one and an AMD one) draws on the Intel, built in: the system's default is the
    // other, and asking for it turns that on and keeps it on while the app runs. Apple's own chips are one device,
    // not low-power, and take the default.
    private static nint LowPower()
    {
        nint all = ObjC.CopyAllDevices();
        nint found = 0;
        nint count = all == 0 ? 0 : ObjC.Send(all, Sel.Count);
        for (nint i = 0; i < count && count > 1; i++)
        {
            nint device = ObjC.Send(all, Sel.ObjectAtIndex, i);
            bool lowPower = (byte)ObjC.Send(device, Sel.IsLowPower) != 0;
            bool removable = (byte)ObjC.Send(device, Sel.IsRemovable) != 0;
            if (lowPower && !removable)
            {
                found = ObjC.Retain(device);
                break;
            }
        }

        ObjC.Release(ref all);
        return found;
    }

    private nint MakeSampler(nint filter)
    {
        nint descriptor = ObjC.Send(ObjC.Send(ObjC.SamplerDescriptorClass, Sel.Alloc), Sel.Init);
        ObjC.Call(descriptor, Sel.SetMinFilter, filter);
        ObjC.Call(descriptor, Sel.SetMagFilter, filter);
        nint sampler = ObjC.Send(Device, Sel.NewSampler, descriptor);
        ObjC.Release(ref descriptor);
        return sampler;
    }

    // The six shaders, each its own library as each is its own source.
    private void Compile()
    {
        long started = Stopwatch.GetTimestamp();
        string[] names = ["quad", "blur", "clear"];
        for (int program = 0; program < names.Length; program++)
        {
            _vertex[program] = Function(names[program] + ".vert", "vs_main");
            _fragment[program] = Function(names[program] + ".frag", "fs_main");
        }

        if (Environment.GetEnvironmentVariable("CUSHTY_GPU_DEBUG") == "1")
        {
            double took = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            Console.Error.WriteLine($"[cushtyui] Metal on {Name}: shaders compiled in {took:F0} ms");
        }
    }

    private nint Function(string name, string entry)
    {
        using Stream stream = typeof(Gpu).Assembly.GetManifestResourceStream($"Shaders/{name}.msl")
            ?? throw new InvalidOperationException($"Embedded shader '{name}' not found.");
        byte[] code = new byte[stream.Length];
        stream.ReadExactly(code);
        nint source = ObjC.String(code);
        nint error = 0;
        nint library = ObjC.Send(Device, Sel.NewLibrary, source, 0, (nint)(&error));
        ObjC.Release(ref source);
        if (library == 0)
        {
            throw new InvalidOperationException($"Compiling shader {name}: {ObjC.Text(error)}");
        }

        nint entryName = ObjC.String(System.Text.Encoding.UTF8.GetBytes(entry));
        nint function = ObjC.Send(library, Sel.NewFunction, entryName);
        ObjC.Release(ref entryName);
        ObjC.Release(ref library);
        return function != 0 ? function : throw new InvalidOperationException($"Shader {name} has no {entry}.");
    }

    /// <summary>The pipeline drawing a program into targets of a format, made the first time it's asked for.</summary>
    public nint Pipeline(Shader program, nint format)
    {
        int formatIndex = format switch
        {
            Mtl.FormatBgra8 => 1,
            Mtl.FormatRgba16Float => 2,
            _ => 0,
        };
        int index = ((int)program * Formats) + formatIndex;
        lock (_lock)
        {
            if (_pipelines[index] == 0)
            {
                _pipelines[index] = MakePipeline(program, format);
            }

            return _pipelines[index];
        }
    }

    private nint MakePipeline(Shader program, nint format)
    {
        nint pool = ObjC.PoolPush();
        try
        {
            nint descriptor = ObjC.Send(ObjC.Send(ObjC.PipelineDescriptorClass, Sel.Alloc), Sel.Init);
            int functions = program == Shader.Erase ? (int)Shader.Quad : (int)program;
            ObjC.Call(descriptor, Sel.SetVertexFunction, _vertex[functions]);
            ObjC.Call(descriptor, Sel.SetFragmentFunction, _fragment[functions]);
            nint colour = ObjC.Send(ObjC.Send(descriptor, Sel.ColorAttachments), Sel.ObjectAtIndex, 0);
            ObjC.Call(colour, Sel.SetPixelFormat, format);
            if (program == Shader.Quad)
            {
                // Premultiplied alpha, as every renderer blends.
                ObjC.Call(colour, Sel.SetBlending, 1);
                ObjC.Call(colour, Sel.SetSourceRgb, Mtl.BlendOne);
                ObjC.Call(colour, Sel.SetDestinationRgb, Mtl.BlendOneMinusSourceAlpha);
                ObjC.Call(colour, Sel.SetSourceAlpha, Mtl.BlendOne);
                ObjC.Call(colour, Sel.SetDestinationAlpha, Mtl.BlendOneMinusSourceAlpha);
            }
            else if (program == Shader.Erase)
            {
                // What's there times one less the shape's coverage.
                ObjC.Call(colour, Sel.SetBlending, 1);
                ObjC.Call(colour, Sel.SetSourceRgb, Mtl.BlendZero);
                ObjC.Call(colour, Sel.SetDestinationRgb, Mtl.BlendOneMinusSourceAlpha);
                ObjC.Call(colour, Sel.SetSourceAlpha, Mtl.BlendZero);
                ObjC.Call(colour, Sel.SetDestinationAlpha, Mtl.BlendOneMinusSourceAlpha);
            }

            nint error = 0;
            nint pipeline = ObjC.Send(Device, Sel.NewPipeline, descriptor, (nint)(&error));
            ObjC.Release(ref descriptor);
            return pipeline != 0
                ? pipeline
                : throw new InvalidOperationException($"Making the {program} pipeline: {ObjC.Text(error)}");
        }
        finally
        {
            ObjC.PoolPop(pool);
        }
    }

    /// <summary>A command queue: one a closed renderer gave back, or a new one.</summary>
    public nint TakeQueue()
    {
        lock (_lock)
        {
            if (_freeQueues.TryPop(out nint queue))
            {
                return queue;
            }

            QueuesMade++;
        }

        nint made = ObjC.Send(Device, Sel.NewCommandQueue);
        return made != 0 ? made : throw new InvalidOperationException("Metal couldn't make a command queue.");
    }

    public void GiveBack(nint queue)
    {
        if (IsLost)
        {
            ObjC.Release(ref queue);
            return;
        }

        lock (_lock)
        {
            _freeQueues.Push(queue);
        }
    }
}
