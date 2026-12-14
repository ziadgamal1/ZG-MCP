using System;

namespace ZG.Mcp.Core
{
    /// <summary>
    /// Unit conversion helpers between Revit internal units (feet, sq ft, cu ft, radians)
    /// and ZG MCP external units (mm, sq m, cu m, degrees).
    /// </summary>
    public static class UnitConverter
    {
        public const double MmPerFoot = 304.8;
        public const double SqMetersPerSqFoot = 0.09290304;
        public const double CuMetersPerCuFoot = 0.028316846592;
        public const double DegreesPerRadian = 180.0 / Math.PI;
        public const double RadiansPerDegree = Math.PI / 180.0;

        public static double FeetToMm(double feet, int decimals = 2)
        {
            return Math.Round(feet * MmPerFoot, decimals, MidpointRounding.AwayFromZero);
        }

        public static double MmToFeet(double mm)
        {
            return mm / MmPerFoot;
        }

        public static double SqFeetToSqMeters(double sqFeet, int decimals = 3)
        {
            return Math.Round(sqFeet * SqMetersPerSqFoot, decimals, MidpointRounding.AwayFromZero);
        }

        public static double CuFeetToCuMeters(double cuFeet, int decimals = 4)
        {
            return Math.Round(cuFeet * CuMetersPerCuFoot, decimals, MidpointRounding.AwayFromZero);
        }

        public static double RadiansToDegrees(double radians, int decimals = 2)
        {
            return Math.Round(radians * DegreesPerRadian, decimals, MidpointRounding.AwayFromZero);
        }

        public static double DegreesToRadians(double degrees)
        {
            return degrees * RadiansPerDegree;
        }

        public static double[] PointFeetToMm(double x, double y, double z, int decimals = 2)
        {
            return new[]
            {
                FeetToMm(x, decimals),
                FeetToMm(y, decimals),
                FeetToMm(z, decimals)
            };
        }
    }
}
