#if RDM_UI_QA
using System.IO;
#endif

namespace AriaFetch;

public partial class App : System.Windows.Application
{
#if RDM_UI_QA
    public App()
    {
        string root = Path.Combine(AppContext.BaseDirectory, "qa-sandbox");
        Environment.SetEnvironmentVariable("ARIAFETCH_DATA_DIR", Path.Combine(root, "state"));
        Environment.SetEnvironmentVariable("ARIAFETCH_DOWNLOAD_DIR", Path.Combine(root, "downloads"));
    }
#endif
}
