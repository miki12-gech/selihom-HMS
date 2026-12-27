using HospitalManagementSystem.Models;

namespace HospitalManagementSystem.Data;

public sealed partial class HospitalRepository
{
    private static void Adjust(SqliteConnection c, Entry e)
    {
        int id = e.Int("Invoice");
        var invoice = c.QuerySingle("SELECT patient_id,amount_paid,invoice_number,service_charges FROM billing WHERE bill_id=? AND cancelled=0",
            r => new { Patient = r.GetInt32(0), Paid = r.GetDecimal(1), Code = r.GetString(2), Total = r.GetDecimal(3) }, id)
            ?? throw new ConflictException("Invoice unavailable.");
        e.Bill = id;
        e.Patient = invoice.Patient;
        e.Set("Invoice number", invoice.Code);
        if (e.Get("Action") == "Refund")
        {
            decimal amount = e.Num("Amount");
            Require(amount > 0 && amount <= invoice.Paid && e.Get("Method") != "", "Choose a method and a refund up to the paid balance.");
            decimal paid = invoice.Paid - amount;
            c.ExecuteNonQuery("UPDATE billing SET amount_paid=?,status=? WHERE bill_id=?", paid, ComputeBillingStatus(invoice.Total, paid), id);
            e.Status = "Refunded";
        }
        else
        {
            Require(invoice.Paid == 0 && e.Num("Amount") == 0, "Only unpaid charges can be cancelled. Leave amount empty.");
            c.ExecuteNonQuery("UPDATE billing SET cancelled=1 WHERE bill_id=?", id);
            e.Set("Cancelled value", invoice.Total);
            e.Status = "Cancelled";
        }
    }

    internal void DeleteUnpaidBill(int id)
    {
        if (_db.ExecuteNonQuery("DELETE FROM billing WHERE bill_id=? AND amount_paid=0 AND NOT EXISTS (SELECT 1 FROM payment_transactions WHERE bill_id=?)", id, id) == 0)
            throw new ConflictException("Invoices with payment history must be retained. Use adjustments.");
    }
}
