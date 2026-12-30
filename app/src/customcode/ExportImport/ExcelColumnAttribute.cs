namespace FlowERP;

[AttributeUsage(AttributeTargets.Property, Inherited = false, AllowMultiple = false)]
public class ExcelColumnAttribute : Attribute
{
    public string Name { get; }

    public ExcelColumnAttribute(string name)
    {
        Name = name;
    }
}
