namespace CushtyUI.Text.Fonts;

/// <summary>
/// The instructions that set the vectors, measure and round distances, and move points. A point or reference past its
/// zone makes the instruction do nothing, as the rasterisers fonts are tested on do, rather than stop the program.
/// </summary>
internal sealed partial class InstructionInterpreter
{
    // How a move along the freedom vector is made: along an axis that is also the projection's, or in general.
    private enum MoveKind
    {
        AlongX,
        AlongY,
        General,
    }

    private MoveKind _moveKind;

    // Works out how points move for a distance measured along the projection vector, and whether projections are
    // along an axis, after any of the three vectors changes.
    private void ComputeMoves()
    {
        long dot = (((long)_state.ProjectionX * _state.FreedomX) + ((long)_state.ProjectionY * _state.FreedomY)
            + 0x2000) >> 14;

        // Nearly parallel vectors move a point by the distance along the freedom vector; nearly perpendicular ones
        // can't move it to a distance along the projection, and leave it.
        const long Parallel = 0x3FFE;
        const long Perpendicular = 0x400;
        if (dot >= Parallel)
        {
            _moveX = _state.FreedomX * 4;
            _moveY = _state.FreedomY * 4;
        }
        else if (dot > -Perpendicular && dot < Perpendicular)
        {
            _moveX = 0;
            _moveY = 0;
        }
        else
        {
            _moveX = (int)(_state.FreedomX * 0x10000L / dot);
            _moveY = (int)(_state.FreedomY * 0x10000L / dot);
        }

        _moveKind = MoveKind.General;
        if (dot >= Parallel && _state.FreedomX == InstructionMath.UnitVector)
        {
            _moveKind = MoveKind.AlongX;
        }
        else if (dot >= Parallel && _state.FreedomY == InstructionMath.UnitVector)
        {
            _moveKind = MoveKind.AlongY;
        }

        _projectAlongX = _state.ProjectionX == InstructionMath.UnitVector;
        _projectAlongY = !_projectAlongX && _state.ProjectionY == InstructionMath.UnitVector;
        _dualAlongX = _state.DualX == InstructionMath.UnitVector;
        _dualAlongY = !_dualAlongX && _state.DualY == InstructionMath.UnitVector;
    }

    // A vector's length along the projection vector.
    private int Project(int x, int y)
    {
        if (_projectAlongX)
        {
            return x;
        }

        return _projectAlongY ? y : InstructionMath.DotFix14(x, y, _state.ProjectionX, _state.ProjectionY);
    }

    // A vector's length along the dual projection vector, which measures original positions.
    private int DualProject(int x, int y)
    {
        if (_dualAlongX)
        {
            return x;
        }

        return _dualAlongY ? y : InstructionMath.DotFix14(x, y, _state.DualX, _state.DualY);
    }

    // The current distance from a point of one zone to a point of another along the projection vector.
    private int ProjectCurrent(GlyphZone toZone, int to, GlyphZone fromZone, int from) => Project(
        unchecked(toZone.CurrentX[to] - fromZone.CurrentX[from]),
        unchecked(toZone.CurrentY[to] - fromZone.CurrentY[from]));

    // The same between original positions, along the dual projection vector.
    private int ProjectOriginal(GlyphZone toZone, int to, GlyphZone fromZone, int from) => DualProject(
        unchecked(toZone.OriginalX[to] - fromZone.OriginalX[from]),
        unchecked(toZone.OriginalY[to] - fromZone.OriginalY[from]));

    // The same between unscaled positions, scaled: the distance as the designer drew it.
    private int ProjectUnscaled(GlyphZone toZone, int to, GlyphZone fromZone, int from)
    {
        int distance = DualProject(
            unchecked(toZone.UnscaledX[to] - fromZone.UnscaledX[from]),
            unchecked(toZone.UnscaledY[to] - fromZone.UnscaledY[from]));
        return InstructionMath.MulFix(distance, UnscaledScale);
    }

    // Moves a point's current position by a distance along the projection vector, and marks it touched. In
    // backward compatibility mode, nothing moves along x, and nothing at all once IUP has run on both axes.
    private void MovePoint(GlyphZone zone, int point, int distance)
    {
        switch (_moveKind)
        {
            case MoveKind.AlongX:
                if (BackwardCompatibility == 0)
                {
                    zone.CurrentX[point] = unchecked(zone.CurrentX[point] + distance);
                }

                zone.Flags[point] |= GlyphZone.TouchedX;
                return;
            case MoveKind.AlongY:
                if (BackwardCompatibility != 7)
                {
                    zone.CurrentY[point] = unchecked(zone.CurrentY[point] + distance);
                }

                zone.Flags[point] |= GlyphZone.TouchedY;
                return;
        }

        if (_moveX != 0)
        {
            if (BackwardCompatibility == 0)
            {
                zone.CurrentX[point] = unchecked(zone.CurrentX[point] + InstructionMath.MulFix(distance, _moveX));
            }

            zone.Flags[point] |= GlyphZone.TouchedX;
        }

        if (_moveY != 0)
        {
            if (BackwardCompatibility != 7)
            {
                zone.CurrentY[point] = unchecked(zone.CurrentY[point] + InstructionMath.MulFix(distance, _moveY));
            }

            zone.Flags[point] |= GlyphZone.TouchedY;
        }
    }

    // Moves a point's original position the same way, untouched.
    private void MoveOriginal(GlyphZone zone, int point, int distance)
    {
        switch (_moveKind)
        {
            case MoveKind.AlongX:
                zone.OriginalX[point] = unchecked(zone.OriginalX[point] + distance);
                return;
            case MoveKind.AlongY:
                zone.OriginalY[point] = unchecked(zone.OriginalY[point] + distance);
                return;
        }

        if (_moveX != 0)
        {
            zone.OriginalX[point] = unchecked(zone.OriginalX[point] + InstructionMath.MulFix(distance, _moveX));
        }

        if (_moveY != 0)
        {
            zone.OriginalY[point] = unchecked(zone.OriginalY[point] + InstructionMath.MulFix(distance, _moveY));
        }
    }

    // Moves a point by a displacement already along the freedom vector, as SHP, SHC, SHZ and SHPIX do.
    private void ShiftPoint(int point, int deltaX, int deltaY, bool touch)
    {
        GlyphZone zone = _zone2;
        if (_state.FreedomX != 0)
        {
            if (BackwardCompatibility == 0)
            {
                zone.CurrentX[point] = unchecked(zone.CurrentX[point] + deltaX);
            }

            if (touch)
            {
                zone.Flags[point] |= GlyphZone.TouchedX;
            }
        }

        if (_state.FreedomY != 0)
        {
            if (BackwardCompatibility != 7)
            {
                zone.CurrentY[point] = unchecked(zone.CurrentY[point] + deltaY);
            }

            if (touch)
            {
                zone.Flags[point] |= GlyphZone.TouchedY;
            }
        }
    }

    // Rounds a distance by the round state, keeping its sign: a distance never rounds across zero.
    private int Round(int distance, int compensation)
    {
        unchecked
        {
            int rounded;
            switch (_state.RoundState)
            {
                case RoundState.ToGrid:
                    rounded = distance >= 0
                        ? Math.Max(InstructionMath.PixelRound(distance + compensation), 0)
                        : Math.Min(-InstructionMath.PixelRound(compensation - distance), 0);
                    return rounded;
                case RoundState.ToHalfGrid:
                    if (distance >= 0)
                    {
                        rounded = InstructionMath.PixelFloor(distance + compensation) + 32;
                        return rounded < 0 ? 32 : rounded;
                    }

                    rounded = -(InstructionMath.PixelFloor(compensation - distance) + 32);
                    return rounded > 0 ? -32 : rounded;
                case RoundState.ToDoubleGrid:
                    rounded = distance >= 0
                        ? Math.Max((distance + compensation + 16) & -32, 0)
                        : Math.Min(-((compensation - distance + 16) & -32), 0);
                    return rounded;
                case RoundState.DownToGrid:
                    rounded = distance >= 0
                        ? Math.Max(InstructionMath.PixelFloor(distance + compensation), 0)
                        : Math.Min(-InstructionMath.PixelFloor(compensation - distance), 0);
                    return rounded;
                case RoundState.UpToGrid:
                    rounded = distance >= 0
                        ? Math.Max(InstructionMath.PixelCeiling(distance + compensation), 0)
                        : Math.Min(-InstructionMath.PixelCeiling(compensation - distance), 0);
                    return rounded;
                case RoundState.Super:
                    return RoundSuper(distance, compensation);
                case RoundState.Super45:
                    return RoundSuper45(distance, compensation);
                default:
                    return RoundOff(distance, compensation);
            }
        }
    }

    // No rounding: only the compensation added, keeping the sign.
    private static int RoundOff(int distance, int compensation)
    {
        unchecked
        {
            if (distance >= 0)
            {
                return Math.Max(distance + compensation, 0);
            }

            return Math.Min(distance - compensation, 0);
        }
    }

    // SROUND's grid: the period, phase and threshold the font chose.
    private int RoundSuper(int distance, int compensation)
    {
        unchecked
        {
            if (distance >= 0)
            {
                int rounded = ((distance + (_threshold - _phase + compensation)) & -_period) + _phase;
                return rounded < 0 ? _phase : rounded;
            }

            int negative = -((_threshold - _phase + compensation - distance) & -_period) - _phase;
            return negative > 0 ? -_phase : negative;
        }
    }

    // S45ROUND's grid, whose period isn't a power of two.
    private int RoundSuper45(int distance, int compensation)
    {
        unchecked
        {
            if (distance >= 0)
            {
                int rounded = ((distance + (_threshold - _phase + compensation)) / _period * _period) + _phase;
                return rounded < 0 ? _phase : rounded;
            }

            int negative = -((_threshold - _phase + compensation - distance) / _period * _period) - _phase;
            return negative > 0 ? -_phase : negative;
        }
    }

    // SROUND and S45ROUND: the grid's period, phase and threshold from the selector's bits, in 26.6.
    private void SetSuperRound(int gridPeriod)
    {
        int selector = Argument(0);
        int period = (selector & 0xC0) switch
        {
            0 => gridPeriod / 2,
            0x80 => gridPeriod * 2,
            _ => gridPeriod,
        };
        int phase = (selector & 0x30) switch
        {
            0 => 0,
            0x10 => period / 4,
            0x20 => period / 2,
            _ => period * 3 / 4,
        };
        int threshold = (selector & 0x0F) == 0 ? period - 1 : ((selector & 0x0F) - 4) * period / 8;
        _period = period >> 8;
        _phase = phase >> 8;
        _threshold = threshold >> 8;
    }

    // SVTCA, SPVTCA and SFVTCA: a vector along y for an even opcode, x for an odd one.
    private void SetVectorsToAxis()
    {
        int x = (_opcode & 1) << 14;
        int y = x ^ InstructionMath.UnitVector;
        if (_opcode < 4)
        {
            _state.ProjectionX = x;
            _state.ProjectionY = y;
            _state.DualX = x;
            _state.DualY = y;
        }

        if ((_opcode & 2) == 0)
        {
            _state.FreedomX = x;
            _state.FreedomY = y;
        }

        ComputeMoves();
    }

    // The unit vector along the line from a point of zone 2 to a point of zone 1, turned a quarter
    // counter-clockwise where asked: false where either point is past its zone. A line from a point to itself is
    // the x axis, and stays unturned for the rest of the instruction.
    private bool VectorAlongLine(
        int to, int from, bool original, ref bool perpendicular, ref int unitX, ref int unitY)
    {
        if ((uint)from >= (uint)_zone2.PointCount || (uint)to >= (uint)_zone1.PointCount)
        {
            return false;
        }

        int[] toX = original ? _zone1.OriginalX : _zone1.CurrentX;
        int[] toY = original ? _zone1.OriginalY : _zone1.CurrentY;
        int[] fromX = original ? _zone2.OriginalX : _zone2.CurrentX;
        int[] fromY = original ? _zone2.OriginalY : _zone2.CurrentY;
        int x = unchecked(toX[to] - fromX[from]);
        int y = unchecked(toY[to] - fromY[from]);
        if (x == 0 && y == 0)
        {
            x = InstructionMath.UnitVector;
            perpendicular = false;
        }

        if (perpendicular)
        {
            (x, y) = (unchecked(-y), x);
        }

        InstructionMath.Normalize(x, y, ref unitX, ref unitY);
        return true;
    }

    // SPVTL.
    private void SetProjectionToLine()
    {
        bool perpendicular = (_opcode & 1) != 0;
        if (VectorAlongLine(
            (ushort)Argument(0),
            (ushort)Argument(1),
            original: false,
            ref perpendicular,
            ref _state.ProjectionX,
            ref _state.ProjectionY))
        {
            _state.DualX = _state.ProjectionX;
            _state.DualY = _state.ProjectionY;
            ComputeMoves();
        }
    }

    // SFVTL.
    private void SetFreedomToLine()
    {
        bool perpendicular = (_opcode & 1) != 0;
        if (VectorAlongLine(
            (ushort)Argument(0),
            (ushort)Argument(1),
            original: false,
            ref perpendicular,
            ref _state.FreedomX,
            ref _state.FreedomY))
        {
            ComputeMoves();
        }
    }

    // SDPVTL: the dual projection vector along the line's original positions, the projection along its current.
    private void SetDualProjectionToLine()
    {
        int to = (ushort)Argument(0);
        int from = (ushort)Argument(1);
        bool perpendicular = (_opcode & 1) != 0;
        if (!VectorAlongLine(to, from, original: true, ref perpendicular, ref _state.DualX, ref _state.DualY))
        {
            return;
        }

        VectorAlongLine(
            to, from, original: false, ref perpendicular, ref _state.ProjectionX, ref _state.ProjectionY);
        ComputeMoves();
    }

    // SPVFS: the projection vector from two 2.14 values on the stack.
    private void SetProjectionFromStack()
    {
        InstructionMath.Normalize(
            (short)Argument(0), (short)Argument(1), ref _state.ProjectionX, ref _state.ProjectionY);
        _state.DualX = _state.ProjectionX;
        _state.DualY = _state.ProjectionY;
        ComputeMoves();
    }

    // SFVFS.
    private void SetFreedomFromStack()
    {
        InstructionMath.Normalize((short)Argument(0), (short)Argument(1), ref _state.FreedomX, ref _state.FreedomY);
        ComputeMoves();
    }

    // SZP0, SZP1, SZP2 and SZPS: 0 the twilight zone, 1 the glyph's points.
    private void SetZonePointer(int which)
    {
        int zoneNumber = Argument(0);
        GlyphZone zone;
        switch (zoneNumber)
        {
            case 0:
                zone = Twilight;
                break;
            case 1:
                zone = Points;
                break;
            default:
                return;
        }

        if (which == 0 || which == 3)
        {
            _zone0 = zone;
            _state.ZonePointer0 = zoneNumber;
        }

        if (which == 1 || which == 3)
        {
            _zone1 = zone;
            _state.ZonePointer1 = zoneNumber;
        }

        if (which == 2 || which == 3)
        {
            _zone2 = zone;
            _state.ZonePointer2 = zoneNumber;
        }
    }

    // GC: a point's current position along the projection vector, or for GC[1] its original along the dual.
    private void GetCoordinate()
    {
        uint point = unchecked((uint)Argument(0));
        if (point >= (uint)_zone2.PointCount)
        {
            Argument(0) = 0;
            return;
        }

        Argument(0) = (_opcode & 1) != 0
            ? DualProject(_zone2.OriginalX[point], _zone2.OriginalY[point])
            : Project(_zone2.CurrentX[point], _zone2.CurrentY[point]);
    }

    // SCFS: moves a point to a coordinate along the projection vector; in the twilight zone, its original with it.
    private void SetCoordinateFromStack()
    {
        int point = (ushort)Argument(0);
        if (point >= _zone2.PointCount)
        {
            return;
        }

        int current = Project(_zone2.CurrentX[point], _zone2.CurrentY[point]);
        MovePoint(_zone2, point, unchecked(Argument(1) - current));
        if (_state.ZonePointer2 == 0)
        {
            _zone2.OriginalX[point] = _zone2.CurrentX[point];
            _zone2.OriginalY[point] = _zone2.CurrentY[point];
        }
    }

    // MD: the distance between two points, current for MD[1], else as drawn (original in the twilight zone).
    private void MeasureDistance()
    {
        int from = (ushort)Argument(1);
        int to = (ushort)Argument(0);
        if (to >= _zone0.PointCount || from >= _zone1.PointCount)
        {
            Argument(0) = 0;
            return;
        }

        if ((_opcode & 1) != 0)
        {
            Argument(0) = ProjectCurrent(_zone0, to, _zone1, from);
        }
        else if (_state.ZonePointer0 == 0 || _state.ZonePointer1 == 0)
        {
            Argument(0) = ProjectOriginal(_zone0, to, _zone1, from);
        }
        else
        {
            Argument(0) = ProjectUnscaled(_zone0, to, _zone1, from);
        }
    }

    // The instructions that take points from the stack, SLOOP times: false where the stack is too short, which
    // ends the instruction. The points are below _newTop, the last pushed first.
    private bool TakeLoopPoints(out int count)
    {
        count = _state.Loop;
        _state.Loop = 1;
        if (_newTop < count)
        {
            return false;
        }

        _newTop -= count;
        WorkBudget -= count;
        return true;
    }

    // FLIPPT: turns on-curve points off and off-curve ones on.
    private void FlipPoints()
    {
        int top = _arguments;
        if (!TakeLoopPoints(out int count) || BackwardCompatibility == 7)
        {
            return;
        }

        for (int taken = 0; taken < count; taken++)
        {
            int point = (ushort)_stack[top - 1 - taken];
            if (point < Points.PointCount)
            {
                Points.Flags[point] ^= GlyphZone.OnCurve;
            }
        }
    }

    // FLIPRGON and FLIPRGOFF: a range of points on or off the curve.
    private void FlipRange(bool on)
    {
        if (BackwardCompatibility == 7)
        {
            return;
        }

        int last = (ushort)Argument(1);
        int first = (ushort)Argument(0);
        if (last >= Points.PointCount || first >= Points.PointCount)
        {
            return;
        }

        for (int point = first; point <= last; point++)
        {
            Points.Flags[point] = on
                ? (byte)(Points.Flags[point] | GlyphZone.OnCurve)
                : (byte)(Points.Flags[point] & ~GlyphZone.OnCurve);
        }
    }

    // How far the reference point has moved along the projection vector, along the freedom vector: rp1 in zone 0
    // for an odd opcode, rp2 in zone 1 for an even one. False where it is past its zone.
    private bool ReferenceDisplacement(out GlyphZone zone, out int reference, out int deltaX, out int deltaY)
    {
        bool odd = (_opcode & 1) != 0;
        zone = odd ? _zone0 : _zone1;
        reference = odd ? _state.ReferencePoint1 : _state.ReferencePoint2;
        deltaX = 0;
        deltaY = 0;
        if ((uint)reference >= (uint)zone.PointCount)
        {
            return false;
        }

        int distance = Project(
            unchecked(zone.CurrentX[reference] - zone.OriginalX[reference]),
            unchecked(zone.CurrentY[reference] - zone.OriginalY[reference]));
        deltaX = InstructionMath.MulFix(distance, _moveX);
        deltaY = InstructionMath.MulFix(distance, _moveY);
        return true;
    }

    // SHP: points moved as the reference point was.
    private void ShiftPoints()
    {
        int top = _arguments;
        int loop = _state.Loop;
        if (!TakeLoopPoints(out int count))
        {
            return;
        }

        // Without a reference point, the loop count stays for the next instruction.
        if (!ReferenceDisplacement(out _, out _, out int deltaX, out int deltaY))
        {
            _state.Loop = loop;
            return;
        }

        for (int taken = 0; taken < count; taken++)
        {
            int point = (ushort)_stack[top - 1 - taken];
            if (point < _zone2.PointCount)
            {
                ShiftPoint(point, deltaX, deltaY, touch: true);
            }
        }
    }

    // SHC: a contour's points moved as the reference point was, the reference itself left.
    private void ShiftContour()
    {
        int contour = (ushort)Argument(0);
        int contours = _state.ZonePointer2 == 0 ? 1 : _zone2.ContourCount;
        if (contour >= contours)
        {
            return;
        }

        if (!ReferenceDisplacement(out GlyphZone zone, out int reference, out int deltaX, out int deltaY))
        {
            return;
        }

        int start = contour == 0 ? 0 : _zone2.ContourEnds[contour - 1] + 1;
        int limit = _state.ZonePointer2 == 0 ? _zone2.PointCount : _zone2.ContourEnds[contour] + 1;
        limit = Math.Min(limit, _zone2.PointCount);
        WorkBudget -= Math.Max(limit - start, 0);
        for (int point = start; point < limit; point++)
        {
            if (zone != _zone2 || reference != point)
            {
                ShiftPoint(point, deltaX, deltaY, touch: true);
            }
        }
    }

    // SHZ: every point of a zone, but the phantom points, moved as the reference point was, untouched.
    private void ShiftZone()
    {
        if ((uint)Argument(0) >= 2)
        {
            return;
        }

        if (!ReferenceDisplacement(out GlyphZone zone, out int reference, out int deltaX, out int deltaY))
        {
            return;
        }

        int limit = 0;
        if (_state.ZonePointer2 == 0)
        {
            limit = _zone2.PointCount;
        }
        else if (_state.ZonePointer2 == 1 && _zone2.ContourCount > 0)
        {
            limit = Math.Min(_zone2.ContourEnds[_zone2.ContourCount - 1] + 1, _zone2.PointCount);
        }

        WorkBudget -= limit;
        for (int point = 0; point < limit; point++)
        {
            if (zone != _zone2 || reference != point)
            {
                ShiftPoint(point, deltaX, deltaY, touch: false);
            }
        }
    }

    // SHPIX: points moved by a distance in pixels along the freedom vector. In backward compatibility mode only
    // along y, and only twilight points, a composite's, or those already moved along y, as for DELTAP.
    private void ShiftByPixels()
    {
        int top = _arguments;
        int amount = Argument(0);
        if (!TakeLoopPoints(out int count))
        {
            return;
        }

        bool inTwilight = _state.ZonePointer0 == 0 || _state.ZonePointer1 == 0 || _state.ZonePointer2 == 0;
        int deltaX = InstructionMath.MulFix14(amount, _state.FreedomX);
        int deltaY = InstructionMath.MulFix14(amount, _state.FreedomY);
        for (int taken = 0; taken < count; taken++)
        {
            int point = (ushort)_stack[top - 1 - taken];
            if (point >= _zone2.PointCount)
            {
                continue;
            }

            if (BackwardCompatibility == 0)
            {
                ShiftPoint(point, deltaX, deltaY, touch: true);
            }
            else if (inTwilight || (BackwardCompatibility != 7 && MayMoveInCompatibility(_zone2, point)))
            {
                ShiftPoint(point, 0, deltaY, touch: true);
            }
        }
    }

    // In backward compatibility mode, what may still move along y: a composite's points where the freedom vector
    // has a y part, and points already moved along y.
    private bool MayMoveInCompatibility(GlyphZone zone, int point) =>
        (IsComposite && _state.FreedomY != 0) || (zone.Flags[point] & GlyphZone.TouchedY) != 0;

    // MSIRP: a point placed at a distance from rp0; in the twilight zone, made there first.
    private void MoveStackIndirectRelative()
    {
        int point = (ushort)Argument(0);
        int distance = Argument(1);
        int reference = _state.ReferencePoint0;
        if (point >= _zone1.PointCount || (uint)reference >= (uint)_zone0.PointCount)
        {
            return;
        }

        if (_state.ZonePointer1 == 0)
        {
            _zone1.OriginalX[point] = _zone0.OriginalX[reference];
            _zone1.OriginalY[point] = _zone0.OriginalY[reference];
            MoveOriginal(_zone1, point, distance);
            _zone1.CurrentX[point] = _zone1.OriginalX[point];
            _zone1.CurrentY[point] = _zone1.OriginalY[point];
        }

        int current = ProjectCurrent(_zone1, point, _zone0, reference);
        MovePoint(_zone1, point, unchecked(distance - current));
        _state.ReferencePoint1 = reference;
        _state.ReferencePoint2 = point;
        if ((_opcode & 1) != 0)
        {
            _state.ReferencePoint0 = point;
        }
    }

    // MDAP: a point touched where it is, rounded for MDAP[1].
    private void MoveDirectAbsolute()
    {
        int point = (ushort)Argument(0);
        if (point >= _zone0.PointCount)
        {
            return;
        }

        int distance = 0;
        if ((_opcode & 1) != 0)
        {
            int current = Project(_zone0.CurrentX[point], _zone0.CurrentY[point]);
            distance = unchecked(Round(current, 0) - current);
        }

        MovePoint(_zone0, point, distance);
        _state.ReferencePoint0 = point;
        _state.ReferencePoint1 = point;
    }

    // MIAP: a point moved to a control value's position, rounded and cut in for MIAP[1].
    private void MoveIndirectAbsolute()
    {
        uint entry = unchecked((uint)Argument(1));
        int point = (ushort)Argument(0);
        if (point < _zone0.PointCount && entry < (uint)_controlValues.Length)
        {
            int distance = _controlValues[entry];
            if (_state.ZonePointer0 == 0)
            {
                _zone0.OriginalX[point] = InstructionMath.MulFix14(distance, _state.FreedomX);
                _zone0.OriginalY[point] = InstructionMath.MulFix14(distance, _state.FreedomY);
                _zone0.CurrentX[point] = _zone0.OriginalX[point];
                _zone0.CurrentY[point] = _zone0.OriginalY[point];
            }

            int original = Project(_zone0.CurrentX[point], _zone0.CurrentY[point]);
            if ((_opcode & 1) != 0)
            {
                if (Difference(distance, original) > _state.ControlValueCutIn)
                {
                    distance = original;
                }

                distance = Round(distance, 0);
            }

            MovePoint(_zone0, point, unchecked(distance - original));
        }

        _state.ReferencePoint0 = point;
        _state.ReferencePoint1 = point;
    }

    // A distance kept at least the minimum distance, on the side of the original.
    private int KeepMinimumDistance(int distance, int original)
    {
        int minimum = _state.MinimumDistance;
        if (original >= 0)
        {
            return distance < minimum ? minimum : distance;
        }

        int negative = unchecked(-minimum);
        return distance > negative ? negative : distance;
    }

    // Wraps a value's absolute difference as the 32-bit arithmetic does.
    private static int Difference(int value, int from)
    {
        int difference = unchecked(value - from);
        return difference < 0 ? unchecked(-difference) : difference;
    }

    // MDRP: a point placed at its original distance from rp0, with the single width, rounding and minimum distance
    // the opcode's bits ask for.
    private void MoveDirectRelative()
    {
        int point = (ushort)Argument(0);
        int reference = _state.ReferencePoint0;
        if (point < _zone1.PointCount && (uint)reference < (uint)_zone0.PointCount)
        {
            int original = _state.ZonePointer0 == 0 || _state.ZonePointer1 == 0
                ? ProjectOriginal(_zone1, point, _zone0, reference)
                : ProjectUnscaled(_zone1, point, _zone0, reference);
            int singleWidth = _state.SingleWidthValue;
            int cutIn = _state.SingleWidthCutIn;
            if (cutIn > 0 && original < unchecked(singleWidth + cutIn) && original > unchecked(singleWidth - cutIn))
            {
                original = original >= 0 ? singleWidth : unchecked(-singleWidth);
            }

            int distance = (_opcode & 4) != 0 ? Round(original, 0) : RoundOff(original, 0);
            if ((_opcode & 8) != 0)
            {
                distance = KeepMinimumDistance(distance, original);
            }

            int current = ProjectCurrent(_zone1, point, _zone0, reference);
            MovePoint(_zone1, point, unchecked(distance - current));
        }

        _state.ReferencePoint1 = _state.ReferencePoint0;
        _state.ReferencePoint2 = point;
        if ((_opcode & 16) != 0)
        {
            _state.ReferencePoint0 = point;
        }
    }

    // MIRP: a point placed at a control value's distance from rp0, with the single width, auto flip, cut-in,
    // rounding and minimum distance the opcode's bits and the state ask for.
    private void MoveIndirectRelative()
    {
        int point = (ushort)Argument(0);
        uint entry = unchecked((uint)(Argument(1) + 1));
        int reference = _state.ReferencePoint0;
        if (point < _zone1.PointCount && entry < (uint)_controlValues.Length + 1
            && (uint)reference < (uint)_zone0.PointCount)
        {
            // Control value -1 is a distance of 0.
            int controlValue = entry == 0 ? 0 : _controlValues[entry - 1];
            if (Difference(controlValue, _state.SingleWidthValue) < _state.SingleWidthCutIn)
            {
                controlValue = controlValue >= 0 ? _state.SingleWidthValue : unchecked(-_state.SingleWidthValue);
            }

            if (_state.ZonePointer1 == 0)
            {
                _zone1.OriginalX[point] = unchecked(_zone0.OriginalX[reference]
                    + InstructionMath.MulFix14(controlValue, _state.FreedomX));
                _zone1.OriginalY[point] = unchecked(_zone0.OriginalY[reference]
                    + InstructionMath.MulFix14(controlValue, _state.FreedomY));
                _zone1.CurrentX[point] = _zone1.OriginalX[point];
                _zone1.CurrentY[point] = _zone1.OriginalY[point];
            }

            int original = ProjectOriginal(_zone1, point, _zone0, reference);
            int current = ProjectCurrent(_zone1, point, _zone0, reference);
            if (_state.AutoFlip && (original ^ controlValue) < 0)
            {
                controlValue = unchecked(-controlValue);
            }

            int distance;
            if ((_opcode & 4) != 0)
            {
                if (_state.ZonePointer0 == _state.ZonePointer1
                    && Difference(controlValue, original) > _state.ControlValueCutIn)
                {
                    controlValue = original;
                }

                distance = Round(controlValue, 0);
            }
            else
            {
                distance = RoundOff(controlValue, 0);
            }

            if ((_opcode & 8) != 0)
            {
                distance = KeepMinimumDistance(distance, original);
            }

            MovePoint(_zone1, point, unchecked(distance - current));
        }

        _state.ReferencePoint1 = _state.ReferencePoint0;
        _state.ReferencePoint2 = point;
        if ((_opcode & 16) != 0)
        {
            _state.ReferencePoint0 = point;
        }
    }

    // ALIGNRP: points moved onto rp0 along the projection vector.
    private void AlignToReference()
    {
        int top = _arguments;
        if (!TakeLoopPoints(out int count))
        {
            return;
        }

        int reference = _state.ReferencePoint0;
        if ((uint)reference >= (uint)_zone0.PointCount)
        {
            return;
        }

        for (int taken = 0; taken < count; taken++)
        {
            int point = (ushort)_stack[top - 1 - taken];
            if (point < _zone1.PointCount)
            {
                int distance = ProjectCurrent(_zone1, point, _zone0, reference);
                MovePoint(_zone1, point, unchecked(-distance));
            }
        }
    }

    // ALIGNPTS: two points moved to the middle of their distance along the projection vector.
    private void AlignPoints()
    {
        int first = (ushort)Argument(0);
        int second = (ushort)Argument(1);
        if (first >= _zone1.PointCount || second >= _zone0.PointCount)
        {
            return;
        }

        int distance = ProjectCurrent(_zone0, second, _zone1, first) / 2;
        MovePoint(_zone1, first, distance);
        MovePoint(_zone0, second, unchecked(-distance));
    }

    // ISECT: a point moved to where two lines cross, or to the middle of their ends where they are nearly parallel.
    private void Intersect()
    {
        int point = (ushort)Argument(0);
        int lineStart1 = (ushort)Argument(1);
        int lineEnd1 = (ushort)Argument(2);
        int lineStart0 = (ushort)Argument(3);
        int lineEnd0 = (ushort)Argument(4);
        if (lineStart0 >= _zone0.PointCount || lineEnd0 >= _zone0.PointCount || lineStart1 >= _zone1.PointCount
            || lineEnd1 >= _zone1.PointCount || point >= _zone2.PointCount)
        {
            return;
        }

        unchecked
        {
            int line0X = _zone0.CurrentX[lineEnd0] - _zone0.CurrentX[lineStart0];
            int line0Y = _zone0.CurrentY[lineEnd0] - _zone0.CurrentY[lineStart0];
            int line1X = _zone1.CurrentX[lineEnd1] - _zone1.CurrentX[lineStart1];
            int line1Y = _zone1.CurrentY[lineEnd1] - _zone1.CurrentY[lineStart1];
            int betweenX = _zone0.CurrentX[lineStart0] - _zone1.CurrentX[lineStart1];
            int betweenY = _zone0.CurrentY[lineStart0] - _zone1.CurrentY[lineStart1];
            int discriminant = InstructionMath.MulDiv(line1X, -line0Y, 64)
                + InstructionMath.MulDiv(line1Y, line0X, 64);
            int dot = InstructionMath.MulDiv(line1X, line0X, 64) + InstructionMath.MulDiv(line1Y, line0Y, 64);

            // Crossing at more than about 3 degrees.
            if (19 * FixedMath.Abs(discriminant) > FixedMath.Abs(dot))
            {
                int along = InstructionMath.MulDiv(betweenX, -line0Y, 64)
                    + InstructionMath.MulDiv(betweenY, line0X, 64);
                int alongX = InstructionMath.MulDiv(along, line1X, discriminant);
                int alongY = InstructionMath.MulDiv(along, line1Y, discriminant);
                _zone2.CurrentX[point] = _zone1.CurrentX[lineStart1] + alongX;
                _zone2.CurrentY[point] = _zone1.CurrentY[lineStart1] + alongY;
            }
            else
            {
                _zone2.CurrentX[point] = (_zone1.CurrentX[lineStart1] + _zone1.CurrentX[lineEnd1]
                    + (_zone0.CurrentX[lineStart0] + _zone0.CurrentX[lineEnd0])) / 4;
                _zone2.CurrentY[point] = (_zone1.CurrentY[lineStart1] + _zone1.CurrentY[lineEnd1]
                    + (_zone0.CurrentY[lineStart0] + _zone0.CurrentY[lineEnd0])) / 4;
            }

            _zone2.Flags[point] |= GlyphZone.Touched;
        }
    }

    // IP: points moved to keep their place between rp1 and rp2 as those have moved.
    private void InterpolatePoints()
    {
        int top = _arguments;
        if (!TakeLoopPoints(out int count))
        {
            return;
        }

        int first = _state.ReferencePoint1;
        int second = _state.ReferencePoint2;
        if ((uint)first >= (uint)_zone0.PointCount)
        {
            return;
        }

        // The twilight zone has no unscaled positions; its originals stand in.
        bool twilight = _state.ZonePointer0 == 0 || _state.ZonePointer1 == 0 || _state.ZonePointer2 == 0;
        int[] baseX = twilight ? _zone0.OriginalX : _zone0.UnscaledX;
        int[] baseY = twilight ? _zone0.OriginalY : _zone0.UnscaledY;
        int originX = baseX[first];
        int originY = baseY[first];
        int currentX = _zone0.CurrentX[first];
        int currentY = _zone0.CurrentY[first];

        int originalRange = 0;
        int currentRange = 0;
        if ((uint)second < (uint)_zone1.PointCount)
        {
            int[] secondX = twilight ? _zone1.OriginalX : _zone1.UnscaledX;
            int[] secondY = twilight ? _zone1.OriginalY : _zone1.UnscaledY;
            originalRange = DualProject(
                unchecked(secondX[second] - originX), unchecked(secondY[second] - originY));
            currentRange = Project(
                unchecked(_zone1.CurrentX[second] - currentX), unchecked(_zone1.CurrentY[second] - currentY));
        }

        int[] pointX = twilight ? _zone2.OriginalX : _zone2.UnscaledX;
        int[] pointY = twilight ? _zone2.OriginalY : _zone2.UnscaledY;
        for (int taken = 0; taken < count; taken++)
        {
            int point = (ushort)_stack[top - 1 - taken];
            if (point >= _zone2.PointCount)
            {
                continue;
            }

            int original = DualProject(unchecked(pointX[point] - originX), unchecked(pointY[point] - originY));
            int current = Project(
                unchecked(_zone2.CurrentX[point] - currentX), unchecked(_zone2.CurrentY[point] - currentY));

            // With no range to scale by, a point keeps its original distance from rp1.
            int target = 0;
            if (original != 0)
            {
                target = originalRange != 0
                    ? InstructionMath.MulDiv(original, currentRange, originalRange)
                    : original;
            }

            MovePoint(_zone2, point, unchecked(target - current));
        }
    }

    // UTP: a point's touch flags cleared along the freedom vector's axes.
    private void UntouchPoint()
    {
        int point = (ushort)Argument(0);
        if (point >= _zone0.PointCount)
        {
            return;
        }

        byte mask = 0xFF;
        if (_state.FreedomX != 0)
        {
            mask &= unchecked((byte)~GlyphZone.TouchedX);
        }

        if (_state.FreedomY != 0)
        {
            mask &= unchecked((byte)~GlyphZone.TouchedY);
        }

        _zone0.Flags[point] &= mask;
    }

    // DELTAP1 to 3: points moved at the pixel sizes each names.
    private void DeltaPoints()
    {
        int top = _arguments;
        int count = DeltaCount();
        int band = DeltaBand(_opcode == 0x5D ? 0 : _opcode - 0x70);
        if (band < 0)
        {
            return;
        }

        int step = 1 << (6 - _state.DeltaShift);
        WorkBudget -= count;
        for (int pair = 0; pair < count; pair++)
        {
            int point = (ushort)_stack[top - 1 - (2 * pair)];
            int exception = _stack[top - 2 - (2 * pair)];
            if (point >= _zone0.PointCount || (exception & 0xF0) != band)
            {
                continue;
            }

            int amount = DeltaAmount(exception, step);
            if (BackwardCompatibility == 0)
            {
                MovePoint(_zone0, point, amount);
            }
            else if (BackwardCompatibility != 7 && MayMoveInCompatibility(_zone0, point))
            {
                MovePoint(_zone0, point, amount);
            }
        }
    }

    // IUP: the points no instruction touched along the axis moved as the touched points around them were, each
    // contour on its own.
    private void InterpolateUntouched()
    {
        if (BackwardCompatibility == 7)
        {
            return;
        }

        if (BackwardCompatibility != 0)
        {
            BackwardCompatibility |= 1 << (_opcode & 1);
        }

        GlyphZone zone = Points;
        if (zone.ContourCount == 0)
        {
            return;
        }

        bool alongX = (_opcode & 1) != 0;
        byte mask = alongX ? GlyphZone.TouchedX : GlyphZone.TouchedY;
        int[] original = alongX ? zone.OriginalX : zone.OriginalY;
        int[] current = alongX ? zone.CurrentX : zone.CurrentY;
        int[] unscaled = alongX ? zone.UnscaledX : zone.UnscaledY;
        var axis = new InterpolationAxis(original, current, unscaled, zone.PointCount);
        WorkBudget -= zone.PointCount;
        int point = 0;
        for (int contour = 0; contour < zone.ContourCount; contour++)
        {
            int end = zone.ContourEnds[contour];
            int start = point;
            if ((uint)end >= (uint)zone.PointCount)
            {
                end = zone.PointCount - 1;
            }

            while (point <= end && (zone.Flags[point] & mask) == 0)
            {
                point++;
            }

            if (point > end)
            {
                continue;
            }

            int firstTouched = point;
            int lastTouched = point;
            point++;
            while (point <= end)
            {
                if ((zone.Flags[point] & mask) != 0)
                {
                    axis.Interpolate(lastTouched + 1, point - 1, lastTouched, point);
                    lastTouched = point;
                }

                point++;
            }

            if (lastTouched == firstTouched)
            {
                axis.Shift(start, end, lastTouched);
            }
            else
            {
                axis.Interpolate(lastTouched + 1, end, lastTouched, firstTouched);
                if (firstTouched > 0)
                {
                    axis.Interpolate(start, firstTouched - 1, lastTouched, firstTouched);
                }
            }
        }
    }

    // One axis of the glyph's points, for IUP.
    private readonly ref struct InterpolationAxis(int[] original, int[] current, int[] unscaled, int count)
    {
        private readonly int[] _original = original;
        private readonly int[] _current = current;
        private readonly int[] _unscaled = unscaled;
        private readonly int _count = count;

        // Moves the points from first to last, but the touched one, as it moved.
        public void Shift(int first, int last, int touched)
        {
            int delta = unchecked(_current[touched] - _original[touched]);
            if (delta == 0)
            {
                return;
            }

            for (int point = first; point < touched; point++)
            {
                _current[point] = unchecked(_current[point] + delta);
            }

            for (int point = touched + 1; point <= last; point++)
            {
                _current[point] = unchecked(_current[point] + delta);
            }
        }

        // Moves the points from first to last, between two touched ones: those outside the pair's span as the
        // nearer of the two moved, those inside in proportion to where they were drawn.
        public void Interpolate(int first, int last, int reference1, int reference2)
        {
            if (first > last || (uint)reference1 >= (uint)_count || (uint)reference2 >= (uint)_count)
            {
                return;
            }

            int unscaled1 = _unscaled[reference1];
            int unscaled2 = _unscaled[reference2];
            if (unscaled1 > unscaled2)
            {
                (unscaled1, unscaled2) = (unscaled2, unscaled1);
                (reference1, reference2) = (reference2, reference1);
            }

            int original1 = _original[reference1];
            int original2 = _original[reference2];
            int current1 = _current[reference1];
            int current2 = _current[reference2];
            int delta1 = unchecked(current1 - original1);
            int delta2 = unchecked(current2 - original2);
            bool degenerate = current1 == current2 || unscaled1 == unscaled2;
            int scale = 0;
            bool scaled = false;
            for (int point = first; point <= last; point++)
            {
                int position = _original[point];
                if (position <= original1)
                {
                    position = unchecked(position + delta1);
                }
                else if (position >= original2)
                {
                    position = unchecked(position + delta2);
                }
                else if (degenerate)
                {
                    position = current1;
                }
                else
                {
                    if (!scaled)
                    {
                        scaled = true;
                        scale = InstructionMath.DivFix(
                            unchecked(current2 - current1), unchecked(unscaled2 - unscaled1));
                    }

                    int along = unchecked(_unscaled[point] - unscaled1);
                    position = unchecked(current1 + InstructionMath.MulFix(along, scale));
                }

                _current[point] = position;
            }
        }
    }
}
