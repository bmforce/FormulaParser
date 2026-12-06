namespace FormulaParser;

public static class FormulaKeywords
{
    public const string AVG = "avg";
    public const string SUM = "sum";
    public const string EMPTY = "empty";
    public const string MONTH_DAYS = "month_days";

    public const string OBJ = "obj";
    public const string PARAMETER = "p";
    public const string ANCESTORS = "anc";
    public const string DESCENDANTS = "desc";
    public const string OBJ_PREFIX = OBJ + ".";
    public const string PARAMETER_PREFIX = PARAMETER + ".";
    public const string OBJECT_PARAMETER_SEPARATOR = "." + PARAMETER + ".";

    public const string MONTH_BEGIN = "month_begin";
    public const string MONTH_NOW = "month_now";
    public const string YEAR_NOW = "year_now";
}
