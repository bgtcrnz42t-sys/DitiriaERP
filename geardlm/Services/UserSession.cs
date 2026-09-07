namespace Nexus.Services
{
    public static class UserSession
    {
        public static int UserID { get; set; }
        public static string UserName { get; set; } = "";
        public static string FullName { get; set; } = "";
        public static string UserRole { get; set; } = "";
        
        // Permissions
        public static bool CanSell { get; set; }
        public static bool CanBuy { get; set; }
        public static bool CanAccessStock { get; set; }
        public static bool CanManageClients { get; set; }
        public static bool CanManageSuppliers { get; set; }

        public static void Login(int id, string username, string fullName, string role, 
            bool canSell, bool canBuy, bool canAccessStock, bool canManageClients, bool canManageSuppliers)
        {
            UserID = id;
            UserName = username;
            FullName = fullName;
            UserRole = role;
            CanSell = canSell;
            CanBuy = canBuy;
            CanAccessStock = canAccessStock;
            CanManageClients = canManageClients;
            CanManageSuppliers = canManageSuppliers;
        }

        public static void Logout()
        {
            UserID = 0;
            UserName = "";
            FullName = "";
            UserRole = "";
            CanSell = false;
            CanBuy = false;
            CanAccessStock = false;
            CanManageClients = false;
            CanManageSuppliers = false;
        }

        public static bool IsAdmin => string.Equals(UserRole, "Admin", StringComparison.OrdinalIgnoreCase);
    }
}
