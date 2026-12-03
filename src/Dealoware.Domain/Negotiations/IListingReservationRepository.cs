namespace Dealoware.Domain.Negotiations;

/// <summary>T13 (spec §5): the reservations a single-item accept makes.</summary>
public interface IListingReservationRepository
{
    /// <summary>
    /// T13 (spec §4.3, step 5.3): adds the holding reservation and saves at once, inside the
    /// accept's transaction, with the listing's move to Reserved on its tracked copy: the
    /// listing's <c>UPDATE</c>, with its version check, then the reservation's <c>INSERT</c>.
    /// A second holding row for the listing is refused by the database's filtered unique index
    /// (<see cref="ListingReservation.HoldingIndexName"/>), which surfaces as the save's fault.
    /// </summary>
    Task HoldAsync(ListingReservation reservation, CancellationToken cancellationToken = default);
}
