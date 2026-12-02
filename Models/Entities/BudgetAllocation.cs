using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace UPMS.Web.Models.Entities
{
    [Table("Budget_Allocation")]
    public class BudgetAllocation
    {
        [Key]
        [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
        [Column("id")]
        public int Id { get; set; }

        [Column("budget_year")]
        public int BudgetYear { get; set; } = DateTime.Today.Year;

        /// <summary>
        /// "CapEx" or "S37"
        /// </summary>
        [Required]
        [StringLength(30)]
        [Column("budget_category")]
        public string BudgetCategory { get; set; } = "CapEx";

        [Required]
        [StringLength(100)]
        [Column("budget_code")]
        public string BudgetCode { get; set; } = string.Empty;

        [StringLength(250)]
        [Column("description")]
        public string? Description { get; set; }

        [Column("allocated_amount", TypeName = "decimal(18, 2)")]
        public decimal AllocatedAmount { get; set; }

        [Column("alert_limit", TypeName = "decimal(18, 2)")]
        public decimal AlertLimit { get; set; } = 0m;

        [Column("manual_adjustment", TypeName = "decimal(18, 2)")]
        public decimal ManualAdjustment { get; set; } = 0m;

        [StringLength(500)]
        [Column("notes")]
        public string? Notes { get; set; }

        [StringLength(100)]
        [Column("updated_by")]
        public string? UpdatedBy { get; set; }

        [Column("updated_at")]
        public DateTime UpdatedAt { get; set; } = DateTime.Now;

        [Column("created_at")]
        public DateTime CreatedAt { get; set; } = DateTime.Now;
    }
}
