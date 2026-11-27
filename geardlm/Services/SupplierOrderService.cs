using System;
using System.Collections.Generic;
using System.Data;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using FirebirdSql.Data.FirebirdClient;
using Nexus.Models;
using Nexus.Reports;
using Nexus.Resources;
using QuestPDF.Fluent;
using QuestPDF.Infrastructure;

namespace Nexus.Services
{
    public class SupplierLookupItem
    {
        public int ID { get; set; }
        public string Nom { get; set; } = "";
        public string Phone { get; set; } = "";
        public string Email { get; set; } = "";
        public string NIF { get; set; } = "";
        public string ICE { get; set; } = "";
        public string RC { get; set; } = "";
        public string NIS { get; set; } = "";
        public string Address { get; set; } = "";
        public decimal Credit { get; set; }
    }

    public class SupplierOrderLineDto
    {
        public int DetailID { get; set; }
        public int ArticleId { get; set; }
        public string Reference { get; set; } = "";
        public string CodeBarres { get; set; } = "";
        public string Designation { get; set; } = "";
        public string Marque { get; set; } = "";
        public string Category { get; set; } = "";
        public string Unit { get; set; } = "Pcs";
        public decimal CurrentStock { get; set; }
        public decimal MinStock { get; set; }
        public decimal OrderQty { get; set; } = 1;
        public decimal UnitPrice { get; set; }
        public string Notes { get; set; } = "";
        public decimal TotalEstimated => OrderQty * UnitPrice;
    }

    public class SupplierOrderSummaryDto
    {
        public int OrderID { get; set; }
        public string OrderNo { get; set; } = "";
        public int SupplierID { get; set; }
        public string SupplierName { get; set; } = "";
        public string SupplierPhone { get; set; } = "";
        public string SupplierEmail { get; set; } = "";
        public DateTime OrderDate { get; set; } = DateTime.Now;
        public DateTime? UpdatedAt { get; set; }
        public int UserID { get; set; }
        public string Status { get; set; } = "Draft";
        public bool HidePrices { get; set; }
        public int ItemsCount { get; set; }
        public decimal TotalQty { get; set; }
        public decimal TotalEstimated { get; set; }
        public string Notes { get; set; } = "";
        public string ConvertedInvoiceNo { get; set; } = "";

        public string OrderDateDisplay => OrderDate.ToString("dd/MM/yyyy HH:mm");
        public string StatusDisplay => SupplierOrderService.TranslateStatus(Status);
        public string TotalDisplay => HidePrices ? Strings.supplier_order_qty_only_badge : $"{TotalEstimated:N2} DA";
    }

    public class SupplierOrderRecordDto : SupplierOrderSummaryDto
    {
        public string Language { get; set; } = "";
        public List<SupplierOrderLineDto> Items { get; set; } = new();
    }

    /// <summary>
    /// Shared service for Supplier Orders (Bon de Commande Fournisseur): DB persistence,
    /// supplier purchase-history filtering, low-stock discovery, PDF rendering, and purchase transfer.
    /// </summary>
    public static class SupplierOrderService
    {
        private static readonly Random _rng = new();

        private const string SupplierPurchaseExistsClause = @"
            EXISTS (
                SELECT 1 FROM Achats a
                WHERE a.ID_Fournisseurs = @suppId
                  AND (
                      (a.Reference IS NOT NULL AND a.Reference <> '' AND LOWER(a.Reference) = LOWER(s.Reference))
                      OR
                      (a.Code_barres IS NOT NULL AND a.Code_barres <> '' AND LOWER(a.Code_barres) = LOWER(s.Code_barres))
                  )
            )";

        public static string TranslateStatus(string? status) => (status ?? "Draft") switch
        {
            "Sent" => Strings.supplier_order_status_sent,
            "Received" => Strings.supplier_order_status_received,
            "Cancelled" => Strings.supplier_order_status_cancelled,
            _ => Strings.supplier_order_status_draft
        };

        public static string GenerateOrderNumber()
        {
            int suffix;
            lock (_rng) suffix = _rng.Next(100, 999);
            return $"BC-{DateTime.Now:yyyyMMdd}-{suffix}";
        }

        public static async Task<List<SupplierLookupItem>> LoadSuppliersAsync()
        {
            var list = new List<SupplierLookupItem>();
            DatabaseService.EnsureSupplierSettingsColumns();
            var dt = await DatabaseService.QueryAsync(
                "SELECT ID_Fournisseurs, Nom, Phone, Email, NIF, ICE, RC, NIS, Address, Credit FROM Fournisseurs WHERE (IsActive IS NULL OR IsActive = 1) ORDER BY Nom");

            foreach (DataRow r in dt.Rows)
            {
                list.Add(new SupplierLookupItem
                {
                    ID = Convert.ToInt32(r["ID_Fournisseurs"]),
                    Nom = S(r, "Nom"),
                    Phone = S(r, "Phone"),
                    Email = S(r, "Email"),
                    NIF = S(r, "NIF"),
                    ICE = S(r, "ICE"),
                    RC = S(r, "RC"),
                    NIS = S(r, "NIS"),
                    Address = S(r, "Address"),
                    Credit = Dec(r, "Credit")
                });
            }
            return list;
        }

        public static async Task<List<SupplierOrderItem>> SearchCatalogProductsAsync(
            string? query,
            int? filterSupplierId = null,
            int limit = 30)
        {
            string clean = (query ?? "").Trim();
            bool hasSupplierFilter = filterSupplierId.HasValue && filterSupplierId.Value > 0;

            if (string.IsNullOrEmpty(clean) && !hasSupplierFilter)
                return new List<SupplierOrderItem>();

            var sb = new StringBuilder();
            sb.Append($"SELECT FIRST {Math.Clamp(limit, 1, 200)} ");
            sb.Append("s.ID_Article, s.Reference, s.Code_barres, s.Designation, s.Marque, s.Category, s.Unit, s.Quant, s.Stock_Min, s.Prix_Achat ");
            sb.Append("FROM Stock s WHERE 1=1 ");

            var parms = new List<FbParameter>();
            if (!string.IsNullOrEmpty(clean))
            {
                sb.Append("AND (LOWER(s.Reference) LIKE @q OR LOWER(s.Code_barres) LIKE @q OR LOWER(s.Designation) LIKE @q) ");
                parms.Add(new FbParameter("@q", $"%{clean.ToLowerInvariant()}%"));
            }

            if (hasSupplierFilter)
            {
                sb.Append("AND ").Append(SupplierPurchaseExistsClause).Append(' ');
                parms.Add(new FbParameter("@suppId", filterSupplierId!.Value));
            }

            sb.Append("ORDER BY s.Designation");

            var dt = await DatabaseService.QueryAsync(sb.ToString(), parms.ToArray());
            return MapCatalogRows(dt);
        }

        public static async Task<SupplierOrderItem?> FindExactProductAsync(string code, int? filterSupplierId = null)
        {
            if (string.IsNullOrWhiteSpace(code)) return null;
            bool hasSupplierFilter = filterSupplierId.HasValue && filterSupplierId.Value > 0;

            var sb = new StringBuilder();
            sb.Append(@"SELECT FIRST 1 s.ID_Article, s.Reference, s.Code_barres, s.Designation, s.Marque, s.Category, s.Unit, s.Quant, s.Stock_Min, s.Prix_Achat
                        FROM Stock s
                        WHERE (s.Code_barres = @code OR s.Reference = @code) ");
            var parms = new List<FbParameter> { new("@code", code.Trim()) };
            if (hasSupplierFilter)
            {
                sb.Append("AND ").Append(SupplierPurchaseExistsClause).Append(' ');
                parms.Add(new FbParameter("@suppId", filterSupplierId!.Value));
            }
            sb.Append("ORDER BY s.Designation");

            var dt = await DatabaseService.QueryAsync(sb.ToString(), parms.ToArray());
            return MapCatalogRows(dt).FirstOrDefault();
        }

        public static async Task<List<SupplierOrderItem>> GetLowStockCandidatesAsync(int? filterSupplierId = null)
        {
            bool hasSupplierFilter = filterSupplierId.HasValue && filterSupplierId.Value > 0;
            var sb = new StringBuilder();
            sb.Append(@"SELECT s.ID_Article, s.Reference, s.Code_barres, s.Designation, s.Marque, s.Category, s.Unit, s.Quant, s.Stock_Min, s.Prix_Achat
                        FROM Stock s
                        WHERE s.Quant <= s.Stock_Min AND s.Stock_Min > 0 ");

            var parms = new List<FbParameter>();
            if (hasSupplierFilter)
            {
                sb.Append("AND ").Append(SupplierPurchaseExistsClause).Append(' ');
                parms.Add(new FbParameter("@suppId", filterSupplierId!.Value));
            }
            sb.Append("ORDER BY s.Designation");

            var dt = await DatabaseService.QueryAsync(sb.ToString(), parms.ToArray());
            var list = MapCatalogRows(dt);
            foreach (var it in list)
                it.OrderQty = Math.Max(1, it.MinStock - it.CurrentStock);
            return list;
        }

        public static async Task<List<SupplierOrderSummaryDto>> GetOrdersAsync(
            string? status = null,
            int? supplierId = null,
            string? search = null,
            int limit = 150)
        {
            DatabaseService.EnsureSupplierOrdersTables();
            var sb = new StringBuilder();
            sb.Append($"SELECT FIRST {Math.Clamp(limit, 1, 500)} ");
            sb.Append(@"o.OrderID, o.OrderNo, o.ID_Fournisseurs, o.SupplierName, o.SupplierPhone, o.SupplierEmail,
                        o.OrderDate, o.UpdatedAt, o.UserID, o.Status, o.HidePrices, o.ItemsCount, o.TotalQty,
                        o.TotalEstimated, o.Notes, o.ConvertedInvoiceNo
                        FROM SupplierOrders o WHERE 1=1 ");

            var parms = new List<FbParameter>();
            if (!string.IsNullOrWhiteSpace(status) && !status.Equals("All", StringComparison.OrdinalIgnoreCase))
            {
                sb.Append("AND LOWER(o.Status) = @st ");
                parms.Add(new FbParameter("@st", status.Trim().ToLowerInvariant()));
            }
            if (supplierId.HasValue && supplierId.Value > 0)
            {
                sb.Append("AND o.ID_Fournisseurs = @sid ");
                parms.Add(new FbParameter("@sid", supplierId.Value));
            }
            if (!string.IsNullOrWhiteSpace(search))
            {
                sb.Append("AND (LOWER(o.OrderNo) LIKE @q OR LOWER(o.SupplierName) LIKE @q OR LOWER(COALESCE(o.ConvertedInvoiceNo,'')) LIKE @q) ");
                parms.Add(new FbParameter("@q", $"%{search.Trim().ToLowerInvariant()}%"));
            }

            sb.Append("ORDER BY o.OrderDate DESC, o.OrderID DESC");

            var dt = await DatabaseService.QueryAsync(sb.ToString(), parms.ToArray());
            var list = new List<SupplierOrderSummaryDto>();
            foreach (DataRow r in dt.Rows)
                list.Add(MapSummaryRow(r));
            return list;
        }

        public static async Task<SupplierOrderRecordDto?> GetOrderByIdAsync(int orderId)
        {
            if (orderId <= 0) return null;
            DatabaseService.EnsureSupplierOrdersTables();

            var dtHead = await DatabaseService.QueryAsync(
                @"SELECT FIRST 1 OrderID, OrderNo, ID_Fournisseurs, SupplierName, SupplierPhone, SupplierEmail,
                         OrderDate, UpdatedAt, UserID, Status, HidePrices, ItemsCount, TotalQty, TotalEstimated, Notes, ConvertedInvoiceNo
                  FROM SupplierOrders WHERE OrderID = @id",
                new[] { new FbParameter("@id", orderId) });

            if (dtHead.Rows.Count == 0) return null;

            var summary = MapSummaryRow(dtHead.Rows[0]);
            var record = new SupplierOrderRecordDto
            {
                OrderID = summary.OrderID,
                OrderNo = summary.OrderNo,
                SupplierID = summary.SupplierID,
                SupplierName = summary.SupplierName,
                SupplierPhone = summary.SupplierPhone,
                SupplierEmail = summary.SupplierEmail,
                OrderDate = summary.OrderDate,
                UpdatedAt = summary.UpdatedAt,
                UserID = summary.UserID,
                Status = summary.Status,
                HidePrices = summary.HidePrices,
                ItemsCount = summary.ItemsCount,
                TotalQty = summary.TotalQty,
                TotalEstimated = summary.TotalEstimated,
                Notes = summary.Notes,
                ConvertedInvoiceNo = summary.ConvertedInvoiceNo
            };

            var dtLines = await DatabaseService.QueryAsync(
                @"SELECT DetailID, ID_Article, Reference, Code_barres, Designation, Marque, Category, Unit,
                         CurrentStock, MinStock, OrderQty, UnitPrice, Notes
                  FROM SupplierOrderDetails
                  WHERE OrderID = @id
                  ORDER BY DetailID ASC",
                new[] { new FbParameter("@id", orderId) });

            foreach (DataRow r in dtLines.Rows)
            {
                record.Items.Add(new SupplierOrderLineDto
                {
                    DetailID = Int(r, "DetailID"),
                    ArticleId = Int(r, "ID_Article"),
                    Reference = S(r, "Reference"),
                    CodeBarres = S(r, "Code_barres"),
                    Designation = S(r, "Designation"),
                    Marque = S(r, "Marque"),
                    Category = S(r, "Category"),
                    Unit = string.IsNullOrWhiteSpace(S(r, "Unit")) ? "Pcs" : S(r, "Unit"),
                    CurrentStock = Dec(r, "CurrentStock"),
                    MinStock = Dec(r, "MinStock"),
                    OrderQty = Dec(r, "OrderQty", 1),
                    UnitPrice = Dec(r, "UnitPrice"),
                    Notes = S(r, "Notes")
                });
            }

            return record;
        }

        public static async Task<(bool Success, int OrderID, string OrderNo, string Error)> SaveOrderAsync(
            SupplierOrderRecordDto order,
            int userId)
        {
            if (order == null || order.Items == null || order.Items.Count == 0)
                return (false, 0, "", Strings.supplier_order_empty_order);

            DatabaseService.EnsureSupplierOrdersTables();

            try
            {
                return await Task.Run(() =>
                {
                    using var conn = new FbConnection(DatabaseService.ConnStr);
                    conn.Open();
                    using var tx = conn.BeginTransaction();

                    string orderNo = string.IsNullOrWhiteSpace(order.OrderNo) ? GenerateOrderNumber() : order.OrderNo.Trim();
                    string status = string.IsNullOrWhiteSpace(order.Status) ? "Draft" : order.Status.Trim();
                    int itemsCount = order.Items.Count;
                    decimal totalQty = order.Items.Sum(x => Math.Max(0, x.OrderQty));
                    decimal totalEstimated = order.Items.Sum(x => Math.Max(0, x.OrderQty) * Math.Max(0, x.UnitPrice));

                    int orderId = order.OrderID;
                    bool isUpdate = orderId > 0 && RecordExists(conn, tx, "SupplierOrders", "OrderID", orderId);

                    if (!isUpdate)
                    {
                        orderId = NextPrimaryKey(conn, tx, "SupplierOrders", "OrderID");
                        using var insHead = conn.CreateCommand();
                        insHead.Transaction = tx;
                        insHead.CommandText = @"
                            INSERT INTO SupplierOrders
                                (OrderID, OrderNo, ID_Fournisseurs, SupplierName, SupplierPhone, SupplierEmail,
                                 OrderDate, UpdatedAt, UserID, Status, HidePrices, ItemsCount, TotalQty, TotalEstimated, Notes, ConvertedInvoiceNo)
                            VALUES
                                (@oid, @ono, @sid, @sname, @sphone, @semail,
                                 @odate, @upd, @uid, @st, @hp, @cnt, @tqty, @test, @notes, @cinv)";
                        BindHeaderParams(insHead, orderId, orderNo, order, userId, status, itemsCount, totalQty, totalEstimated, isInsert: true);
                        insHead.ExecuteNonQuery();
                    }
                    else
                    {
                        using var updHead = conn.CreateCommand();
                        updHead.Transaction = tx;
                        updHead.CommandText = @"
                            UPDATE SupplierOrders SET
                                OrderNo = @ono,
                                ID_Fournisseurs = @sid,
                                SupplierName = @sname,
                                SupplierPhone = @sphone,
                                SupplierEmail = @semail,
                                UpdatedAt = @upd,
                                Status = @st,
                                HidePrices = @hp,
                                ItemsCount = @cnt,
                                TotalQty = @tqty,
                                TotalEstimated = @test,
                                Notes = @notes
                            WHERE OrderID = @oid";
                        BindHeaderParams(updHead, orderId, orderNo, order, userId, status, itemsCount, totalQty, totalEstimated, isInsert: false);
                        updHead.ExecuteNonQuery();

                        using var delLines = conn.CreateCommand();
                        delLines.Transaction = tx;
                        delLines.CommandText = "DELETE FROM SupplierOrderDetails WHERE OrderID = @oid";
                        delLines.Parameters.AddWithValue("@oid", orderId);
                        delLines.ExecuteNonQuery();
                    }

                    int nextDetailId = NextPrimaryKey(conn, tx, "SupplierOrderDetails", "DetailID");
                    foreach (var line in order.Items)
                    {
                        using var insLine = conn.CreateCommand();
                        insLine.Transaction = tx;
                        insLine.CommandText = @"
                            INSERT INTO SupplierOrderDetails
                                (DetailID, OrderID, ID_Article, Reference, Code_barres, Designation, Marque, Category, Unit,
                                 CurrentStock, MinStock, OrderQty, UnitPrice, Notes)
                            VALUES
                                (@did, @oid, @aid, @ref, @cb, @des, @marq, @cat, @unit, @cstock, @mstock, @oqty, @uprice, @notes)";
                        insLine.Parameters.AddWithValue("@did", nextDetailId++);
                        insLine.Parameters.AddWithValue("@oid", orderId);
                        insLine.Parameters.AddWithValue("@aid", line.ArticleId);
                        insLine.Parameters.AddWithValue("@ref", Trunc(line.Reference, 100));
                        insLine.Parameters.AddWithValue("@cb", Trunc(line.CodeBarres, 100));
                        insLine.Parameters.AddWithValue("@des", Trunc(line.Designation, 250));
                        insLine.Parameters.AddWithValue("@marq", Trunc(line.Marque, 120));
                        insLine.Parameters.AddWithValue("@cat", Trunc(line.Category, 120));
                        insLine.Parameters.AddWithValue("@unit", Trunc(string.IsNullOrWhiteSpace(line.Unit) ? "Pcs" : line.Unit, 50));
                        insLine.Parameters.AddWithValue("@cstock", line.CurrentStock);
                        insLine.Parameters.AddWithValue("@mstock", line.MinStock);
                        insLine.Parameters.AddWithValue("@oqty", line.OrderQty);
                        insLine.Parameters.AddWithValue("@uprice", line.UnitPrice);
                        insLine.Parameters.AddWithValue("@notes", Trunc(line.Notes, 500));
                        insLine.ExecuteNonQuery();
                    }

                    tx.Commit();
                    return (true, orderId, orderNo, "");
                });
            }
            catch (Exception ex)
            {
                AppLogger.Error("SupplierOrder", "SaveOrderAsync failed.", ex);
                return (false, 0, "", ex.Message);
            }
        }

        public static async Task<bool> UpdateOrderStatusAsync(int orderId, string status, string? convertedInvoiceNo = null)
        {
            if (orderId <= 0 || string.IsNullOrWhiteSpace(status)) return false;
            DatabaseService.EnsureSupplierOrdersTables();
            try
            {
                string sql = convertedInvoiceNo != null
                    ? "UPDATE SupplierOrders SET Status = @st, ConvertedInvoiceNo = @inv, UpdatedAt = @upd WHERE OrderID = @id"
                    : "UPDATE SupplierOrders SET Status = @st, UpdatedAt = @upd WHERE OrderID = @id";

                var parms = new List<FbParameter>
                {
                    new("@st", status.Trim()),
                    new("@upd", DateTime.Now),
                    new("@id", orderId)
                };
                if (convertedInvoiceNo != null)
                    parms.Add(new FbParameter("@inv", Trunc(convertedInvoiceNo.Trim(), 80)));

                await DatabaseService.ExecuteAsync(sql, parms.ToArray());
                return true;
            }
            catch (Exception ex)
            {
                AppLogger.Error("SupplierOrder", $"UpdateOrderStatusAsync failed for {orderId}.", ex);
                return false;
            }
        }

        public static async Task<bool> DeleteOrderAsync(int orderId)
        {
            if (orderId <= 0) return false;
            DatabaseService.EnsureSupplierOrdersTables();
            try
            {
                await DatabaseService.ExecuteTransactionAsync(
                    new[]
                    {
                        "DELETE FROM SupplierOrderDetails WHERE OrderID = @id",
                        "DELETE FROM SupplierOrders WHERE OrderID = @id"
                    },
                    new[]
                    {
                        new[] { new FbParameter("@id", orderId) },
                        new[] { new FbParameter("@id", orderId) }
                    });
                return true;
            }
            catch (Exception ex)
            {
                AppLogger.Error("SupplierOrder", $"DeleteOrderAsync failed for {orderId}.", ex);
                return false;
            }
        }

        public static List<SupplierOrderLineDto> ToLineDtos(IEnumerable<SupplierOrderItem> items) =>
            items.Select(x => new SupplierOrderLineDto
            {
                ArticleId = x.ArticleId,
                Reference = x.Reference,
                CodeBarres = x.CodeBarres,
                Designation = x.Designation,
                Marque = x.Marque,
                Category = x.Category,
                Unit = x.Unit,
                CurrentStock = x.CurrentStock,
                MinStock = x.MinStock,
                OrderQty = x.OrderQty,
                UnitPrice = x.UnitPrice,
                Notes = x.Notes
            }).ToList();

        public static List<SupplierOrderItem> FromLineDtos(IEnumerable<SupplierOrderLineDto> lines) =>
            lines.Select(x => new SupplierOrderItem
            {
                ArticleId = x.ArticleId,
                Reference = x.Reference,
                CodeBarres = x.CodeBarres,
                Designation = x.Designation,
                Marque = x.Marque,
                Category = x.Category,
                Unit = x.Unit,
                CurrentStock = x.CurrentStock,
                MinStock = x.MinStock,
                OrderQty = x.OrderQty,
                UnitPrice = x.UnitPrice,
                Notes = x.Notes
            }).ToList();

        /// <summary>
        /// Enriches items loaded from a supplier order with current selling prices, TVA, and min stock from Stock.
        /// Keeps ordered quantity and ordered unit price intact.
        /// </summary>
        public static async Task EnrichPurchaseItemsFromStockAsync(IList<PurchaseItem> purchaseItems)
        {
            foreach (var p in purchaseItems)
            {
                try
                {
                    DataTable dt;
                    if (!string.IsNullOrWhiteSpace(p.Reference))
                    {
                        dt = await DatabaseService.QueryAsync(
                            @"SELECT FIRST 1 Code_barres, Designation, Marque, Category, Unit, Prix_Achat, Prix_Gros, Prix_Detail, STOCK_MIN, TVA
                              FROM Stock WHERE LOWER(Reference) = LOWER(@r) OR LOWER(Code_barres) = LOWER(@c)",
                            new[]
                            {
                                new FbParameter("@r", p.Reference.Trim()),
                                new FbParameter("@c", (p.CodeBarres ?? "").Trim())
                            });
                    }
                    else if (!string.IsNullOrWhiteSpace(p.CodeBarres))
                    {
                        dt = await DatabaseService.QueryAsync(
                            @"SELECT FIRST 1 Code_barres, Designation, Marque, Category, Unit, Prix_Achat, Prix_Gros, Prix_Detail, STOCK_MIN, TVA
                              FROM Stock WHERE LOWER(Code_barres) = LOWER(@c)",
                            new[] { new FbParameter("@c", p.CodeBarres.Trim()) });
                    }
                    else continue;

                    if (dt.Rows.Count > 0)
                    {
                        var r = dt.Rows[0];
                        if (string.IsNullOrWhiteSpace(p.CodeBarres)) p.CodeBarres = S(r, "Code_barres");
                        if (string.IsNullOrWhiteSpace(p.Marque)) p.Marque = S(r, "Marque");
                        if (string.IsNullOrWhiteSpace(p.Category)) p.Category = S(r, "Category");
                        if (string.IsNullOrWhiteSpace(p.Unit)) p.Unit = S(r, "Unit", "Pcs");
                        if (p.Price <= 0) p.Price = Dec(r, "Prix_Achat");
                        p.PrixGros = Dec(r, "Prix_Gros");
                        p.PrixDetail = Dec(r, "Prix_Detail");
                        if (r.Table.Columns.Contains("STOCK_MIN") && r["STOCK_MIN"] != DBNull.Value)
                            p.StockMin = Convert.ToDecimal(r["STOCK_MIN"]);
                        if (r.Table.Columns.Contains("TVA") && r["TVA"] != DBNull.Value)
                            p.Tva = Convert.ToDecimal(r["TVA"]);
                    }
                }
                catch { }
            }
        }

        public static async Task<byte[]?> GeneratePdfBytesAsync(
            SupplierOrderRecordDto? inlineOrder,
            int orderId = 0,
            bool? hidePricesOverride = null,
            string? langOverride = null)
        {
            try
            {
                try { QuestPDF.Settings.License = LicenseType.Community; } catch { }

                SupplierOrderRecordDto? src = inlineOrder;
                if ((src == null || src.Items == null || src.Items.Count == 0) && orderId > 0)
                    src = await GetOrderByIdAsync(orderId);

                if (src == null || src.Items == null || src.Items.Count == 0)
                    return null;

                var shop = await DatabaseService.GetShopInfoAsync();
                var report = new SupplierOrderReport(shop ?? new ShopInfo())
                {
                    OrderNo = string.IsNullOrWhiteSpace(src.OrderNo) ? GenerateOrderNumber() : src.OrderNo,
                    OrderDate = src.OrderDate == default ? DateTime.Now : src.OrderDate,
                    SupplierName = src.SupplierName,
                    SupplierPhone = src.SupplierPhone,
                    SupplierEmail = src.SupplierEmail,
                    Notes = src.Notes,
                    HidePrices = hidePricesOverride ?? src.HidePrices,
                    Language = !string.IsNullOrEmpty(langOverride) ? langOverride : src.Language,
                    Items = FromLineDtos(src.Items)
                };

                if (src.SupplierID > 0)
                {
                    var dtSupp = await DatabaseService.QueryAsync(
                        "SELECT FIRST 1 Nom, Phone, Email, NIF, ICE, RC, NIS, Address FROM Fournisseurs WHERE ID_Fournisseurs = @id",
                        new[] { new FbParameter("@id", src.SupplierID) });
                    if (dtSupp.Rows.Count > 0)
                    {
                        var r = dtSupp.Rows[0];
                        if (string.IsNullOrWhiteSpace(report.SupplierName)) report.SupplierName = S(r, "Nom");
                        if (string.IsNullOrWhiteSpace(report.SupplierPhone)) report.SupplierPhone = S(r, "Phone");
                        if (string.IsNullOrWhiteSpace(report.SupplierEmail)) report.SupplierEmail = S(r, "Email");
                        report.SupplierNIF = S(r, "NIF");
                        report.SupplierICE = S(r, "ICE");
                        report.SupplierRC = S(r, "RC");
                        report.SupplierNIS = S(r, "NIS");
                        report.SupplierAddress = S(r, "Address");
                    }
                }

                return await Task.Run(() => report.GeneratePdf());
            }
            catch (Exception ex)
            {
                AppLogger.Error("SupplierOrder", "GeneratePdfBytesAsync failed.", ex);
                return null;
            }
        }

        private static List<SupplierOrderItem> MapCatalogRows(DataTable dt)
        {
            var list = new List<SupplierOrderItem>();
            foreach (DataRow r in dt.Rows)
            {
                list.Add(new SupplierOrderItem
                {
                    ArticleId = Int(r, "ID_Article"),
                    Reference = S(r, "Reference"),
                    CodeBarres = S(r, "Code_barres"),
                    Designation = S(r, "Designation"),
                    Marque = S(r, "Marque"),
                    Category = S(r, "Category"),
                    Unit = string.IsNullOrWhiteSpace(S(r, "Unit")) ? "Pcs" : S(r, "Unit"),
                    CurrentStock = Dec(r, "Quant"),
                    MinStock = Dec(r, "Stock_Min"),
                    UnitPrice = Dec(r, "Prix_Achat")
                });
            }
            return list;
        }

        private static SupplierOrderSummaryDto MapSummaryRow(DataRow r) => new()
        {
            OrderID = Int(r, "OrderID"),
            OrderNo = S(r, "OrderNo"),
            SupplierID = Int(r, "ID_Fournisseurs"),
            SupplierName = S(r, "SupplierName"),
            SupplierPhone = S(r, "SupplierPhone"),
            SupplierEmail = S(r, "SupplierEmail"),
            OrderDate = r.Table.Columns.Contains("OrderDate") && r["OrderDate"] != DBNull.Value
                ? Convert.ToDateTime(r["OrderDate"]) : DateTime.Now,
            UpdatedAt = r.Table.Columns.Contains("UpdatedAt") && r["UpdatedAt"] != DBNull.Value
                ? Convert.ToDateTime(r["UpdatedAt"]) : null,
            UserID = Int(r, "UserID"),
            Status = string.IsNullOrWhiteSpace(S(r, "Status")) ? "Draft" : S(r, "Status"),
            HidePrices = Int(r, "HidePrices") == 1,
            ItemsCount = Int(r, "ItemsCount"),
            TotalQty = Dec(r, "TotalQty"),
            TotalEstimated = Dec(r, "TotalEstimated"),
            Notes = S(r, "Notes"),
            ConvertedInvoiceNo = S(r, "ConvertedInvoiceNo")
        };

        private static void BindHeaderParams(
            FbCommand cmd, int orderId, string orderNo, SupplierOrderRecordDto order,
            int userId, string status, int itemsCount, decimal totalQty, decimal totalEstimated, bool isInsert)
        {
            cmd.Parameters.AddWithValue("@oid", orderId);
            cmd.Parameters.AddWithValue("@ono", Trunc(orderNo, 50));
            cmd.Parameters.AddWithValue("@sid", order.SupplierID);
            cmd.Parameters.AddWithValue("@sname", Trunc(order.SupplierName, 200));
            cmd.Parameters.AddWithValue("@sphone", Trunc(order.SupplierPhone, 80));
            cmd.Parameters.AddWithValue("@semail", Trunc(order.SupplierEmail, 150));
            if (isInsert)
            {
                cmd.Parameters.AddWithValue("@odate", order.OrderDate == default ? DateTime.Now : order.OrderDate);
                cmd.Parameters.AddWithValue("@uid", userId);
                cmd.Parameters.AddWithValue("@cinv", Trunc(order.ConvertedInvoiceNo, 80));
            }
            cmd.Parameters.AddWithValue("@upd", DateTime.Now);
            cmd.Parameters.AddWithValue("@st", Trunc(status, 20));
            cmd.Parameters.AddWithValue("@hp", order.HidePrices ? 1 : 0);
            cmd.Parameters.AddWithValue("@cnt", itemsCount);
            cmd.Parameters.AddWithValue("@tqty", totalQty);
            cmd.Parameters.AddWithValue("@test", totalEstimated);
            cmd.Parameters.AddWithValue("@notes", Trunc(order.Notes, 1000));
        }

        private static bool RecordExists(FbConnection conn, FbTransaction tx, string table, string col, int id)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = $"SELECT FIRST 1 1 FROM {table} WHERE {col} = @id";
            cmd.Parameters.AddWithValue("@id", id);
            var res = cmd.ExecuteScalar();
            return res != null && res != DBNull.Value;
        }

        private static int NextPrimaryKey(FbConnection conn, FbTransaction tx, string table, string col)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = $"SELECT COALESCE(MAX({col}), 0) + 1 FROM {table}";
            var res = cmd.ExecuteScalar();
            return res != null && res != DBNull.Value ? Convert.ToInt32(res) : 1;
        }

        private static string Trunc(string? s, int maxLen)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Length <= maxLen ? s : s[..maxLen];
        }

        private static string S(DataRow r, string col, string def = "") =>
            r.Table.Columns.Contains(col) && r[col] != DBNull.Value ? (r[col]?.ToString() ?? def) : def;

        private static int Int(DataRow r, string col, int def = 0) =>
            r.Table.Columns.Contains(col) && r[col] != DBNull.Value && int.TryParse(r[col].ToString(), out int v) ? v : def;

        private static decimal Dec(DataRow r, string col, decimal def = 0) =>
            r.Table.Columns.Contains(col) && r[col] != DBNull.Value && decimal.TryParse(r[col].ToString(), out decimal v) ? v : def;
    }
}
