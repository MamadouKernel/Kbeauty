import type { components } from '../api/api.generated';

type PackageInfo = components['schemas']['PackageInfo'];

/** A service as the catalogue, the booking page and the counter know it; `package` is set for a package. */
export interface Choosable {
  readonly id: string;
  readonly name: string;
  readonly package?: PackageInfo | null;
}

/** What the client really gets: the services of a package, or the service itself. */
function treatments(service: Choosable): readonly string[] {
  return service.package?.parts.map((p) => p.id) ?? [service.id];
}

function overlap(a: Choosable, b: Choosable): boolean {
  const items = treatments(b);
  return treatments(a).some((id) => items.includes(id));
}

/** Name of the chosen package that already contains this plain service, if any. */
export function coveredBy(service: Choosable, chosen: readonly Choosable[]): string | null {
  return service.package
    ? null
    : (chosen.find((c) => c.package && overlap(c, service))?.name ?? null);
}

/** Ticks or unticks a service. A package takes the place of what it already contains: nobody pays twice for the same thing. */
export function toggleChoice(
  services: readonly Choosable[],
  chosenIds: readonly string[],
  id: string,
): string[] {
  const service = services.find((s) => s.id === id);
  if (!service || chosenIds.includes(id)) {
    return chosenIds.filter((x) => x !== id);
  }

  return [
    ...services.filter((s) => chosenIds.includes(s.id) && !overlap(s, service)).map((s) => s.id),
    id,
  ];
}

/** "Coupe, Forfait Mariée (Coiffure + Maquillage)": the services of an appointment, with the content of the packages. */
export function linesText(
  lines: readonly { name: string; included?: readonly string[] | null }[],
): string {
  return lines
    .map((l) => (l.included?.length ? `${l.name} (${l.included.join(' + ')})` : l.name))
    .join(', ');
}
