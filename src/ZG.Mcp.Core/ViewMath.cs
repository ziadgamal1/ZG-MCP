using System;
using System.Collections.Generic;

namespace ZG.Mcp.Core
{
    public readonly struct Vec3Mm
    {
        public double X { get; }
        public double Y { get; }
        public double Z { get; }

        public Vec3Mm(double x, double y, double z)
        {
            X = x;
            Y = y;
            Z = z;
        }

        public double[] ToArray(int decimals = 2) => new[]
        {
            Math.Round(X, decimals, MidpointRounding.AwayFromZero),
            Math.Round(Y, decimals, MidpointRounding.AwayFromZero),
            Math.Round(Z, decimals, MidpointRounding.AwayFromZero)
        };
    }

    public sealed class BboxMm
    {
        public Vec3Mm Min { get; }
        public Vec3Mm Max { get; }

        public BboxMm(Vec3Mm min, Vec3Mm max)
        {
            Min = new Vec3Mm(Math.Min(min.X, max.X), Math.Min(min.Y, max.Y), Math.Min(min.Z, max.Z));
            Max = new Vec3Mm(Math.Max(min.X, max.X), Math.Max(min.Y, max.Y), Math.Max(min.Z, max.Z));
        }

        public double SizeX => Max.X - Min.X;
        public double SizeY => Max.Y - Min.Y;
        public double SizeZ => Max.Z - Min.Z;
    }

    /// <summary>
    /// Right-handed section box specification in millimetres, ready to map directly onto
    /// Revit's BoundingBoxXYZ (Origin + orthonormal BasisX/BasisY/BasisZ + local Min/Max).
    /// BasisX = right along cut line, BasisY = up (0,0,1), BasisZ = BasisX x BasisY.
    /// Cut plane is at LocalMax.Z = 0; view looks in -BasisZ down to LocalMin.Z = -depth.
    /// </summary>
    public sealed class SectionBoxSpecMm
    {
        public Vec3Mm OriginMm { get; set; }
        public Vec3Mm BasisX { get; set; }
        public Vec3Mm BasisY { get; set; }
        public Vec3Mm BasisZ { get; set; }
        public Vec3Mm LocalMinMm { get; set; }
        public Vec3Mm LocalMaxMm { get; set; }
    }

    public sealed class UniqueNameResolution
    {
        public bool Ok { get; set; }
        public bool Collided { get; set; }
        public string ResolvedName { get; set; }
        public string SuggestedName { get; set; }
    }

    public sealed class AffineFrameMm
    {
        public Vec3Mm OriginMm { get; }
        public Vec3Mm BasisX { get; }
        public Vec3Mm BasisY { get; }
        public Vec3Mm BasisZ { get; }

        public static AffineFrameMm Identity { get; } = new AffineFrameMm(
            new Vec3Mm(0, 0, 0),
            new Vec3Mm(1, 0, 0),
            new Vec3Mm(0, 1, 0),
            new Vec3Mm(0, 0, 1));

        public AffineFrameMm(Vec3Mm originMm, Vec3Mm basisX, Vec3Mm basisY, Vec3Mm basisZ)
        {
            OriginMm = originMm;
            BasisX = basisX;
            BasisY = basisY;
            BasisZ = basisZ;
        }

        public Vec3Mm ToWorld(Vec3Mm local)
        {
            return new Vec3Mm(
                OriginMm.X + local.X * BasisX.X + local.Y * BasisY.X + local.Z * BasisZ.X,
                OriginMm.Y + local.X * BasisX.Y + local.Y * BasisY.Y + local.Z * BasisZ.Y,
                OriginMm.Z + local.X * BasisX.Z + local.Y * BasisY.Z + local.Z * BasisZ.Z);
        }

        public Vec3Mm ToLocal(Vec3Mm world)
        {
            double dx = world.X - OriginMm.X;
            double dy = world.Y - OriginMm.Y;
            double dz = world.Z - OriginMm.Z;

            // Solve M * local = d using Cramer's rule so non-unit or skewed affine frames work too.
            double a00 = BasisX.X, a01 = BasisY.X, a02 = BasisZ.X;
            double a10 = BasisX.Y, a11 = BasisY.Y, a12 = BasisZ.Y;
            double a20 = BasisX.Z, a21 = BasisY.Z, a22 = BasisZ.Z;

            double det = a00 * (a11 * a22 - a12 * a21)
                       - a01 * (a10 * a22 - a12 * a20)
                       + a02 * (a10 * a21 - a11 * a20);

            if (Math.Abs(det) < 1e-12)
            {
                return new Vec3Mm(
                    dx * BasisX.X + dy * BasisX.Y + dz * BasisX.Z,
                    dx * BasisY.X + dy * BasisY.Y + dz * BasisY.Z,
                    dx * BasisZ.X + dy * BasisZ.Y + dz * BasisZ.Z);
            }

            double invDet = 1.0 / det;
            double lx = (dx * (a11 * a22 - a12 * a21) - a01 * (dy * a22 - a12 * dz) + a02 * (dy * a21 - a11 * dz)) * invDet;
            double ly = (a00 * (dy * a22 - a12 * dz) - dx * (a10 * a22 - a12 * a20) + a02 * (a10 * dz - dy * a20)) * invDet;
            double lz = (a00 * (a11 * dz - dy * a21) - a01 * (a10 * dz - dy * a20) + dx * (a10 * a21 - a11 * a20)) * invDet;
            return new Vec3Mm(lx, ly, lz);
        }
    }

    public static class ViewMath
    {
        public const double DefaultSectionDepthMm = 3000.0;
        public const double DefaultSectionHeightMm = 4000.0;
        public const double DefaultSectionBottomOffsetMm = -500.0;
        public const double DefaultPaddingMm = 500.0;
        public const double CropCompareToleranceMm = 5.0;

        /// <summary>
        /// Transforms all 8 corners of a world-space bounding box into a view's local frame (mm).
        /// </summary>
        public static BboxMm TransformWorldBoxToViewLocal(BboxMm worldBox, AffineFrameMm viewToWorld)
        {
            if (worldBox == null) throw new ArgumentNullException(nameof(worldBox));
            AffineFrameMm frame = viewToWorld ?? AffineFrameMm.Identity;
            return TransformBoxCorners(worldBox, frame.ToLocal);
        }

        /// <summary>
        /// Transforms all 8 corners of a view-local bounding box into world coordinates (mm).
        /// </summary>
        public static BboxMm TransformViewBoxToWorld(BboxMm localBox, AffineFrameMm viewToWorld)
        {
            if (localBox == null) throw new ArgumentNullException(nameof(localBox));
            AffineFrameMm frame = viewToWorld ?? AffineFrameMm.Identity;
            return TransformBoxCorners(localBox, frame.ToWorld);
        }

        /// <summary>
        /// Verifies that an actual regenerated crop box matches the requested view-local XY bounds
        /// within toleranceMm (default 5 mm), even if Revit shifted the crop transform origin.
        /// </summary>
        public static bool TryVerifyCropMatch(
            BboxMm requestedLocalXy,
            AffineFrameMm requestedFrame,
            BboxMm actualLocal,
            AffineFrameMm actualFrame,
            double toleranceMm,
            out double maxDiffMm,
            out string error)
        {
            maxDiffMm = 0.0;
            error = null;

            if (requestedLocalXy == null || actualLocal == null)
            {
                error = "Crop box could not be read back after regeneration.";
                return false;
            }

            AffineFrameMm reqF = requestedFrame ?? AffineFrameMm.Identity;
            AffineFrameMm actF = actualFrame ?? AffineFrameMm.Identity;

            BboxMm actualInReqFrame = TransformBoxCorners(actualLocal, p => reqF.ToLocal(actF.ToWorld(p)));

            double dMinX = Math.Abs(actualInReqFrame.Min.X - requestedLocalXy.Min.X);
            double dMinY = Math.Abs(actualInReqFrame.Min.Y - requestedLocalXy.Min.Y);
            double dMaxX = Math.Abs(actualInReqFrame.Max.X - requestedLocalXy.Max.X);
            double dMaxY = Math.Abs(actualInReqFrame.Max.Y - requestedLocalXy.Max.Y);

            maxDiffMm = Math.Round(Math.Max(Math.Max(dMinX, dMinY), Math.Max(dMaxX, dMaxY)), 2);
            if (maxDiffMm > toleranceMm + 1e-6)
            {
                error = $"View crop did not match requested bounds after regeneration (max difference {maxDiffMm} mm > {toleranceMm} mm tolerance). " +
                        $"Requested view XY: [{Math.Round(requestedLocalXy.Min.X, 1)}, {Math.Round(requestedLocalXy.Min.Y, 1)}]..[{Math.Round(requestedLocalXy.Max.X, 1)}, {Math.Round(requestedLocalXy.Max.Y, 1)}] mm; " +
                        $"actual: [{Math.Round(actualInReqFrame.Min.X, 1)}, {Math.Round(actualInReqFrame.Min.Y, 1)}]..[{Math.Round(actualInReqFrame.Max.X, 1)}, {Math.Round(actualInReqFrame.Max.Y, 1)}] mm.";
                return false;
            }

            return true;
        }

        private static BboxMm TransformBoxCorners(BboxMm box, Func<Vec3Mm, Vec3Mm> map)
        {
            double[] xs = { box.Min.X, box.Max.X };
            double[] ys = { box.Min.Y, box.Max.Y };
            double[] zs = { box.Min.Z, box.Max.Z };

            double minX = double.PositiveInfinity, minY = double.PositiveInfinity, minZ = double.PositiveInfinity;
            double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity, maxZ = double.NegativeInfinity;

            for (int ix = 0; ix < 2; ix++)
            for (int iy = 0; iy < 2; iy++)
            for (int iz = 0; iz < 2; iz++)
            {
                Vec3Mm p = map(new Vec3Mm(xs[ix], ys[iy], zs[iz]));
                if (p.X < minX) minX = p.X;
                if (p.Y < minY) minY = p.Y;
                if (p.Z < minZ) minZ = p.Z;
                if (p.X > maxX) maxX = p.X;
                if (p.Y > maxY) maxY = p.Y;
                if (p.Z > maxZ) maxZ = p.Z;
            }

            return new BboxMm(new Vec3Mm(minX, minY, minZ), new Vec3Mm(maxX, maxY, maxZ));
        }

        /// <summary>
        /// Computes a right-handed section box in mm from two 3D cut-line endpoints in mm.
        /// Looking from start -> end, the section cuts along the line and looks to the left (-BasisZ).
        /// </summary>
        public static bool TryComputeSectionBoxFromTwoPoints(
            Vec3Mm startMm,
            Vec3Mm endMm,
            double depthMm,
            double heightMm,
            double bottomOffsetMm,
            double horizontalPaddingMm,
            out SectionBoxSpecMm spec,
            out string error)
        {
            spec = null;
            error = null;

            if (!IsFinite(startMm) || !IsFinite(endMm))
            {
                error = "Section start and end points must contain finite numbers.";
                return false;
            }
            if (depthMm <= 1.0 || double.IsNaN(depthMm) || double.IsInfinity(depthMm))
            {
                error = "depthMm must be greater than 1 mm.";
                return false;
            }
            if (heightMm <= 1.0 || double.IsNaN(heightMm) || double.IsInfinity(heightMm))
            {
                error = "heightMm must be greater than 1 mm.";
                return false;
            }
            if (horizontalPaddingMm < 0.0 || double.IsNaN(horizontalPaddingMm) || double.IsInfinity(horizontalPaddingMm))
            {
                error = "paddingMm must be >= 0.";
                return false;
            }

            double dx = endMm.X - startMm.X;
            double dy = endMm.Y - startMm.Y;
            double horizontalLen = Math.Sqrt(dx * dx + dy * dy);
            if (horizontalLen < 1.0)
            {
                error = "Section startMm and endMm must be at least 1 mm apart in XY.";
                return false;
            }

            double ux = dx / horizontalLen;
            double uy = dy / horizontalLen;

            // Right-handed basis: BasisX = right (along line), BasisY = up (0,0,1), BasisZ = BasisX x BasisY = (uy, -ux, 0)
            var basisX = new Vec3Mm(ux, uy, 0.0);
            var basisY = new Vec3Mm(0.0, 0.0, 1.0);
            var basisZ = new Vec3Mm(uy, -ux, 0.0);

            double baseZ = Math.Min(startMm.Z, endMm.Z);
            var origin = new Vec3Mm(
                (startMm.X + endMm.X) * 0.5,
                (startMm.Y + endMm.Y) * 0.5,
                baseZ);

            double halfW = horizontalLen * 0.5 + horizontalPaddingMm;
            double minY = bottomOffsetMm;
            double maxY = bottomOffsetMm + heightMm;

            spec = new SectionBoxSpecMm
            {
                OriginMm = origin,
                BasisX = basisX,
                BasisY = basisY,
                BasisZ = basisZ,
                LocalMinMm = new Vec3Mm(-halfW, minY, -depthMm),
                LocalMaxMm = new Vec3Mm(halfW, maxY, 0.0)
            };
            return true;
        }

        /// <summary>
        /// Computes a section box spanning a target world bounding box with padding on every side.
        /// direction: north (+Y), south (-Y), east (+X), west (-X).
        /// </summary>
        public static bool TryComputeSectionBoxFromBbox(
            BboxMm bbox,
            double paddingMm,
            string direction,
            out SectionBoxSpecMm spec,
            out string error)
        {
            spec = null;
            error = null;

            if (bbox == null)
            {
                error = "Bounding box is required.";
                return false;
            }
            if (paddingMm < 0.0 || double.IsNaN(paddingMm) || double.IsInfinity(paddingMm))
            {
                error = "paddingMm must be >= 0.";
                return false;
            }

            BboxMm padded = ExpandBbox(bbox, paddingMm);
            string dir = (direction ?? "north").Trim().ToLowerInvariant();

            Vec3Mm start;
            Vec3Mm end;
            double depth;

            switch (dir)
            {
                case "north":
                    // Cut along south face looking north (+Y)
                    start = new Vec3Mm(padded.Min.X, padded.Min.Y, padded.Min.Z);
                    end = new Vec3Mm(padded.Max.X, padded.Min.Y, padded.Min.Z);
                    depth = Math.Max(100.0, padded.SizeY);
                    break;
                case "south":
                    // Cut along north face looking south (-Y)
                    start = new Vec3Mm(padded.Max.X, padded.Max.Y, padded.Min.Z);
                    end = new Vec3Mm(padded.Min.X, padded.Max.Y, padded.Min.Z);
                    depth = Math.Max(100.0, padded.SizeY);
                    break;
                case "east":
                    // Cut along west face looking east (+X)
                    start = new Vec3Mm(padded.Min.X, padded.Max.Y, padded.Min.Z);
                    end = new Vec3Mm(padded.Min.X, padded.Min.Y, padded.Min.Z);
                    depth = Math.Max(100.0, padded.SizeX);
                    break;
                case "west":
                    // Cut along east face looking west (-X)
                    start = new Vec3Mm(padded.Max.X, padded.Min.Y, padded.Min.Z);
                    end = new Vec3Mm(padded.Max.X, padded.Max.Y, padded.Min.Z);
                    depth = Math.Max(100.0, padded.SizeX);
                    break;
                default:
                    error = $"Invalid section direction '{direction}'. Use north, south, east, or west.";
                    return false;
            }

            double height = Math.Max(100.0, padded.SizeZ);
            return TryComputeSectionBoxFromTwoPoints(
                start,
                end,
                depthMm: depth,
                heightMm: height,
                bottomOffsetMm: 0.0,
                horizontalPaddingMm: 0.0,
                out spec,
                out error);
        }

        public static BboxMm ExpandBbox(BboxMm bbox, double paddingMm)
        {
            if (bbox == null) throw new ArgumentNullException(nameof(bbox));
            if (paddingMm < 0.0 || double.IsNaN(paddingMm) || double.IsInfinity(paddingMm))
                throw new ArgumentOutOfRangeException(nameof(paddingMm), "Padding must be >= 0.");

            return new BboxMm(
                new Vec3Mm(bbox.Min.X - paddingMm, bbox.Min.Y - paddingMm, bbox.Min.Z - paddingMm),
                new Vec3Mm(bbox.Max.X + paddingMm, bbox.Max.Y + paddingMm, bbox.Max.Z + paddingMm));
        }

        public static bool TryUnionBboxes(IReadOnlyList<BboxMm> boxes, double paddingMm, out BboxMm result, out string error)
        {
            result = null;
            error = null;
            if (boxes == null || boxes.Count == 0)
            {
                error = "At least one bounding box is required.";
                return false;
            }
            if (paddingMm < 0.0 || double.IsNaN(paddingMm) || double.IsInfinity(paddingMm))
            {
                error = "paddingMm must be >= 0.";
                return false;
            }

            double minX = double.PositiveInfinity, minY = double.PositiveInfinity, minZ = double.PositiveInfinity;
            double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity, maxZ = double.NegativeInfinity;

            foreach (BboxMm b in boxes)
            {
                if (b == null) continue;
                if (b.Min.X < minX) minX = b.Min.X;
                if (b.Min.Y < minY) minY = b.Min.Y;
                if (b.Min.Z < minZ) minZ = b.Min.Z;
                if (b.Max.X > maxX) maxX = b.Max.X;
                if (b.Max.Y > maxY) maxY = b.Max.Y;
                if (b.Max.Z > maxZ) maxZ = b.Max.Z;
            }

            if (double.IsInfinity(minX))
            {
                error = "No valid bounding boxes found.";
                return false;
            }

            result = ExpandBbox(new BboxMm(new Vec3Mm(minX, minY, minZ), new Vec3Mm(maxX, maxY, maxZ)), paddingMm);
            return true;
        }

        private static bool IsFinite(Vec3Mm v)
        {
            return !double.IsNaN(v.X) && !double.IsInfinity(v.X) &&
                   !double.IsNaN(v.Y) && !double.IsInfinity(v.Y) &&
                   !double.IsNaN(v.Z) && !double.IsInfinity(v.Z);
        }
    }

    public static class UniqueNameHelper
    {
        /// <summary>
        /// Checks desiredName against existingNames (case-insensitive, matching Revit view naming).
        /// On collision, suggests "Name (2)", "Name (3)", etc., and accepts it when uniqueName is true.
        /// </summary>
        public static UniqueNameResolution Resolve(string desiredName, IEnumerable<string> existingNames, bool uniqueName)
        {
            string trimmed = (desiredName ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(trimmed))
            {
                return new UniqueNameResolution
                {
                    Ok = false,
                    Collided = false,
                    ResolvedName = null,
                    SuggestedName = null
                };
            }

            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (existingNames != null)
            {
                foreach (string existing in existingNames)
                {
                    if (!string.IsNullOrWhiteSpace(existing))
                        set.Add(existing.Trim());
                }
            }

            if (!set.Contains(trimmed))
            {
                return new UniqueNameResolution
                {
                    Ok = true,
                    Collided = false,
                    ResolvedName = trimmed,
                    SuggestedName = trimmed
                };
            }

            int suffix = 2;
            string candidate = $"{trimmed} ({suffix})";
            while (set.Contains(candidate))
            {
                suffix++;
                candidate = $"{trimmed} ({suffix})";
            }

            return new UniqueNameResolution
            {
                Ok = uniqueName,
                Collided = true,
                ResolvedName = uniqueName ? candidate : null,
                SuggestedName = candidate
            };
        }
    }
}
