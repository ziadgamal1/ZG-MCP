using System;
using Autodesk.Revit.DB;

namespace ZG.Mcp.Revit.Compat
{
    /// <summary>
    /// Isolates Revit API version differences across Revit 2022-2027
    /// (ElementId int vs long, ForgeTypeId units, etc.).
    /// </summary>
    public static class RevitCompat
    {
        public static bool Supports64BitIds =>
#if REVIT2024_OR_GREATER
            true;
#else
            false;
#endif

        public static long GetIdValue(ElementId id)
        {
            if (id == null) return -1L;
#if REVIT2024_OR_GREATER
            return id.Value;
#else
            return id.IntegerValue;
#endif
        }

        public static ElementId CreateElementId(long value)
        {
#if REVIT2024_OR_GREATER
            return new ElementId(value);
#else
            return new ElementId(checked((int)value));
#endif
        }

        public static bool IsValidId(ElementId id)
        {
            return id != null && id != ElementId.InvalidElementId;
        }

        public static string GetUnitLabel(ForgeTypeId unitTypeId)
        {
            if (unitTypeId == null || unitTypeId.Empty())
                return null;

            try
            {
                return LabelUtils.GetLabelForUnit(unitTypeId);
            }
            catch
            {
                return unitTypeId.TypeId;
            }
        }

        public static string GetParameterUnitLabel(Parameter parameter)
        {
            if (parameter == null || parameter.StorageType != StorageType.Double)
                return null;

            try
            {
                ForgeTypeId unitTypeId = parameter.GetUnitTypeId();
                return GetUnitLabel(unitTypeId);
            }
            catch
            {
                return null;
            }
        }

        public static string GetDocumentSpecUnitLabel(Document doc, ForgeTypeId specTypeId)
        {
            if (doc == null || specTypeId == null)
                return null;

            try
            {
                FormatOptions opts = doc.GetUnits().GetFormatOptions(specTypeId);
                return GetUnitLabel(opts.GetUnitTypeId());
            }
            catch
            {
                return null;
            }
        }
    }
}
