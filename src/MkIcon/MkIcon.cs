namespace ClaudeMonitor
{
    /// <summary>Build step: writes the program's icon file from the same drawing code the program uses.</summary>
    static class MkIcon
    {
        static void Main(string[] args)
        {
            Theme.Use(false);
            Logo.WriteIco(args[0], 16, 20, 24, 32, 40, 48, 64, 128, 256);
        }
    }
}
