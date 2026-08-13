namespace CustomsPostalLogistics.PostalSorting.Contracts;

public sealed record SortPlanEntryDocument(
    PostalRoutingCode RoutingCode,
    LogicalSortDestination LogicalDestination,
    PhysicalSortPort PhysicalPort);
