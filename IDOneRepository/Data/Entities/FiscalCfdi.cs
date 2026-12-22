using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace IDOneRepository.Data.Entities;

// Partial read mapping for the Rails-owned fiscal table.
[Table("fiscal_cfdis")]
public class FiscalCfdi
{
    [Key, Column("id")]
    public long Id { get; set; }
    [Column("uuid")]
    public string? Uuid { get; set; }
    [Column("status")]
    public int? Status { get; set; }
    [Column("sat_observation", TypeName = "jsonb")]
    public string? SatObservation { get; set; }
    [Column("sat_last_attempt_at", TypeName = "timestamp without time zone")]
    public DateTime? SatLastAttemptAt { get; set; }
    [Column("sat_last_error")]
    public string? SatLastError { get; set; }
}
