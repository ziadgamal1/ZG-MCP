using System;
using System.Collections.Generic;

namespace ZG.Mcp.Core
{
    public sealed class StairsTypeLimitsMm
    {
        public double MaxRiserHeightMm { get; }
        public double MinTreadDepthMm { get; }
        public double MinRunWidthMm { get; }

        public StairsTypeLimitsMm(double maxRiserHeightMm, double minTreadDepthMm, double minRunWidthMm)
        {
            MaxRiserHeightMm = maxRiserHeightMm;
            MinTreadDepthMm = minTreadDepthMm;
            MinRunWidthMm = minRunWidthMm;
        }
    }

    public sealed class StairsRunPlanMm
    {
        public Vec3Mm StartMm { get; }
        public Vec3Mm EndMm { get; }
        public int Risers { get; }
        public double LengthMm { get; }
        public double BaseElevationMm { get; }

        public StairsRunPlanMm(Vec3Mm startMm, Vec3Mm endMm, int risers, double lengthMm, double baseElevationMm)
        {
            StartMm = startMm;
            EndMm = endMm;
            Risers = risers;
            LengthMm = lengthMm;
            BaseElevationMm = baseElevationMm;
        }
    }

    public sealed class StairsPlanMm
    {
        public int Risers { get; set; }
        public double RiserMm { get; set; }
        public double TreadMm { get; set; }
        public double WidthMm { get; set; }
        public bool HasLanding { get; set; }
        public string Turn { get; set; }
        public List<StairsRunPlanMm> Runs { get; set; } = new List<StairsRunPlanMm>();
    }

    /// <summary>
    /// Pure Revit-free stair geometry and StairsType limit validation (all lengths in mm).
    /// </summary>
    public static class StairsMath
    {
        public const double DefaultWidthMm = 1000.0;
        public const double DefaultPreferredTreadMm = 280.0;
        public const double MinTotalHeightMm = 100.0;
        public const double MinRiserHeightMm = 50.0;

        /// <summary>
        /// Resolves stair run horizontal direction from an optional [x,y,z] vector or angle in degrees (CCW from +X).
        /// Defaults to +X (1, 0) when both are omitted.
        /// </summary>
        public static bool TryResolveDirection(
            Vec3Mm? vector,
            double? degrees,
            out double ux,
            out double uy,
            out string error)
        {
            ux = 1.0;
            uy = 0.0;
            error = null;

            if (vector.HasValue && degrees.HasValue)
            {
                error = "Specify either a direction vector or an angle in degrees, not both.";
                return false;
            }

            if (degrees.HasValue)
            {
                if (double.IsNaN(degrees.Value) || double.IsInfinity(degrees.Value))
                {
                    error = "Direction angle must be a finite number in degrees.";
                    return false;
                }
                double rad = UnitConverter.DegreesToRadians(degrees.Value);
                ux = Math.Cos(rad);
                uy = Math.Sin(rad);
                return true;
            }

            if (vector.HasValue)
            {
                double vx = vector.Value.X;
                double vy = vector.Value.Y;
                if (double.IsNaN(vx) || double.IsInfinity(vx) || double.IsNaN(vy) || double.IsInfinity(vy))
                {
                    error = "Direction vector components must be finite numbers.";
                    return false;
                }
                double len = Math.Sqrt(vx * vx + vy * vy);
                if (len < 1e-6)
                {
                    error = "Direction vector must have a non-zero horizontal (XY) component.";
                    return false;
                }
                ux = vx / len;
                uy = vy / len;
                return true;
            }

            return true;
        }

        /// <summary>
        /// Computes riser count, riser height, tread depth, and run geometry, validating every
        /// value against the Revit StairsType's limits and returning allowed values on error.
        /// </summary>
        public static bool TryPlanStairs(
            double baseElevMm,
            double topElevMm,
            Vec3Mm startMm,
            double ux,
            double uy,
            double widthMm,
            bool landing,
            string turn,
            StairsTypeLimitsMm limits,
            out StairsPlanMm plan,
            out string error,
            int? desiredRisers = null,
            double? desiredTreadMm = null)
        {
            plan = null;
            error = null;

            if (limits == null)
            {
                error = "StairsType limits are required.";
                return false;
            }

            double dirLen = Math.Sqrt(ux * ux + uy * uy);
            if (double.IsNaN(dirLen) || dirLen < 1e-6)
            {
                error = "Horizontal stair direction must be non-zero.";
                return false;
            }
            ux /= dirLen;
            uy /= dirLen;

            double totalHeightMm = topElevMm - baseElevMm;
            if (double.IsNaN(totalHeightMm) || double.IsInfinity(totalHeightMm) || totalHeightMm < MinTotalHeightMm)
            {
                error = $"topLevel ({Math.Round(topElevMm, 1)} mm) must be at least {MinTotalHeightMm} mm above baseLevel ({Math.Round(baseElevMm, 1)} mm).";
                return false;
            }

            double maxRiser = limits.MaxRiserHeightMm;
            double minTread = limits.MinTreadDepthMm;
            double minWidth = limits.MinRunWidthMm;

            if (maxRiser <= 1.0 || minTread <= 1.0)
            {
                error = $"StairsType has invalid limits (maxRiserHeight={Math.Round(maxRiser, 1)} mm, minTreadDepth={Math.Round(minTread, 1)} mm).";
                return false;
            }

            if (double.IsNaN(widthMm) || double.IsInfinity(widthMm) || widthMm < minWidth - 1e-3)
            {
                error = $"Requested stair width {Math.Round(widthMm, 1)} mm is narrower than the StairsType minimum run width ({Math.Round(minWidth, 1)} mm). Allowed width: >= {Math.Round(minWidth, 1)} mm.";
                return false;
            }

            string normalizedTurn = (turn ?? "straight").Trim().ToLowerInvariant();
            if (normalizedTurn != "straight" && normalizedTurn != "left" && normalizedTurn != "right")
            {
                error = $"Invalid turn '{turn}'. Allowed values: straight, left, right.";
                return false;
            }

            int minStructuralRisers = landing ? 4 : 2;
            int minAllowedRisers = Math.Max(minStructuralRisers, (int)Math.Ceiling(totalHeightMm / maxRiser - 1e-9));
            int maxPracticalRisers = Math.Max(minAllowedRisers, (int)Math.Floor(totalHeightMm / MinRiserHeightMm));

            int risers;
            if (desiredRisers.HasValue)
            {
                risers = desiredRisers.Value;
                if (risers < minAllowedRisers)
                {
                    double impliedRiser = risers > 0 ? totalHeightMm / risers : double.PositiveInfinity;
                    error = $"Requested {risers} riser(s) gives {Math.Round(impliedRiser, 1)} mm per riser, exceeding StairsType maximum riser height {Math.Round(maxRiser, 1)} mm. Allowed risers: >= {minAllowedRisers} (for {Math.Round(totalHeightMm, 1)} mm rise).";
                    return false;
                }
                if (risers > maxPracticalRisers)
                {
                    double impliedRiser = totalHeightMm / risers;
                    error = $"Requested {risers} riser(s) gives {Math.Round(impliedRiser, 1)} mm per riser, below {MinRiserHeightMm} mm minimum practical riser height. Allowed risers: {minAllowedRisers}..{maxPracticalRisers}.";
                    return false;
                }
            }
            else
            {
                risers = minAllowedRisers;
            }

            double riserMm = totalHeightMm / risers;
            if (riserMm > maxRiser + 1e-3)
            {
                error = $"Computed riser height {Math.Round(riserMm, 1)} mm exceeds StairsType maximum riser height {Math.Round(maxRiser, 1)} mm. Allowed risers: >= {minAllowedRisers}.";
                return false;
            }

            double treadMm;
            if (desiredTreadMm.HasValue)
            {
                treadMm = desiredTreadMm.Value;
                if (double.IsNaN(treadMm) || double.IsInfinity(treadMm) || treadMm < minTread - 1e-3)
                {
                    error = $"Requested tread depth {Math.Round(treadMm, 1)} mm is less than StairsType minimum tread depth {Math.Round(minTread, 1)} mm. Allowed tread depth: >= {Math.Round(minTread, 1)} mm.";
                    return false;
                }
            }
            else
            {
                treadMm = Math.Max(minTread, DefaultPreferredTreadMm);
            }

            var runs = new List<StairsRunPlanMm>();
            if (!landing)
            {
                double runLen = (risers - 1) * treadMm;
                var runStart = new Vec3Mm(startMm.X, startMm.Y, baseElevMm);
                var runEnd = new Vec3Mm(startMm.X + ux * runLen, startMm.Y + uy * runLen, baseElevMm);
                runs.Add(new StairsRunPlanMm(runStart, runEnd, risers, runLen, baseElevMm));
            }
            else
            {
                int r1 = risers / 2;
                int r2 = risers - r1;
                double len1 = (r1 - 1) * treadMm;
                double len2 = (r2 - 1) * treadMm;
                double midElev = baseElevMm + r1 * riserMm;

                var r1Start = new Vec3Mm(startMm.X, startMm.Y, baseElevMm);
                var r1End = new Vec3Mm(startMm.X + ux * len1, startMm.Y + uy * len1, baseElevMm);
                runs.Add(new StairsRunPlanMm(r1Start, r1End, r1, len1, baseElevMm));

                double ux2, uy2;
                Vec3Mm r2Start;
                if (normalizedTurn == "straight")
                {
                    ux2 = ux;
                    uy2 = uy;
                    double landingDepth = Math.Max(widthMm, DefaultWidthMm);
                    r2Start = new Vec3Mm(r1End.X + ux * landingDepth, r1End.Y + uy * landingDepth, midElev);
                }
                else if (normalizedTurn == "left")
                {
                    ux2 = -uy;
                    uy2 = ux;
                    double halfW = widthMm * 0.5;
                    r2Start = new Vec3Mm(
                        r1End.X + ux * halfW + ux2 * halfW,
                        r1End.Y + uy * halfW + uy2 * halfW,
                        midElev);
                }
                else // right
                {
                    ux2 = uy;
                    uy2 = -ux;
                    double halfW = widthMm * 0.5;
                    r2Start = new Vec3Mm(
                        r1End.X + ux * halfW + ux2 * halfW,
                        r1End.Y + uy * halfW + uy2 * halfW,
                        midElev);
                }

                var r2End = new Vec3Mm(r2Start.X + ux2 * len2, r2Start.Y + uy2 * len2, midElev);
                runs.Add(new StairsRunPlanMm(r2Start, r2End, r2, len2, midElev));
            }

            plan = new StairsPlanMm
            {
                Risers = risers,
                RiserMm = Math.Round(riserMm, 2),
                TreadMm = Math.Max(minTread, Math.Round(treadMm, 4)),
                WidthMm = Math.Round(widthMm, 2),
                HasLanding = landing,
                Turn = normalizedTurn,
                Runs = runs
            };
            return true;
        }
    }
}
