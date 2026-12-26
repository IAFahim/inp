using Studio.Authoring;

namespace Inp.UnityHost.Editor
{
    public sealed class InputJsonExport : IJsonExport
    {
        public string Id => "com.iafahim.inp";
        public string DisplayName => "Input program";
        public bool CanExport => InputExport.CanExport;
        public void Write(string directory) => InputExport.Write(directory);
    }
}
