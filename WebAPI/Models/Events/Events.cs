using System;
using System.Collections.Generic; // Добавлено для поддержки ICollection
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using WebAPI.Models.Users;

namespace WebAPI.Models.Events
{
    [Table("Events")]
    public class Event
    {
        [Key]
        [Column("Id")]
        public int Id { get; set; }

        [Required]
        [Column("UserId")]
        public int UserId { get; set; }

        [Required]
        [Column("Title")]
        [MaxLength(255)]
        public string Title { get; set; } = string.Empty;

        [Column("Description")]
        public string? Description { get; set; }

        [Required]
        [Column("StartDate")]
        public DateTime StartDate { get; set; }

        [Required]
        [Column("EndDate")]
        public DateTime EndDate { get; set; }

        // --- Новые поля для поддержки повторяющихся событий ---

        [Required]
        [Column("IsRecurring")]
        public bool IsRecurring { get; set; } = false;

        [Column("RRule")]
        [MaxLength(500)]
        public string? RRule { get; set; }

        // ------------------------------------------------------

        [ForeignKey("UserId")]
        public User? User { get; set; }

        // --- Новое поле для поддержки участников совместных событий ---

        public ICollection<EventParticipant> Participants { get; set; } = new List<EventParticipant>();
    }
}
