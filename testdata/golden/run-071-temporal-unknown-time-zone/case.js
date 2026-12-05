const settings = { zone: 'Mars/Olympus' };
const now = new Temporal.ZonedDateTime(0n, settings.zone);
console.log(now.toString());
