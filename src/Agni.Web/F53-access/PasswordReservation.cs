namespace Agni.Web.Access;

internal readonly record struct PasswordReservation(TimeSpan Wait, int? PuzzleAfter = null);
