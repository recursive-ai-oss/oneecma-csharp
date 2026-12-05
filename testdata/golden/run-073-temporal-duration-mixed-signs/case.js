const spans = [{ hours: 1 }, { minutes: -5 }];
const total = Temporal.Duration.from({ hours: spans[0].hours, minutes: spans[1].minutes });
console.log(total.toString());
