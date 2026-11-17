using System.Threading.Tasks;

namespace Nexus.Views
{
    /// <summary>
    /// Contract for views that support smart, on-demand data refresh when activated via tab switching.
    /// Operates with zero timers and zero background polling (0% idle CPU overhead).
    /// </summary>
    public interface IRefreshableTab
    {
        Task RefreshDataAsync();
    }
}
