const a = Temporal.PlainDate.from('2024-03-10');
const b = Temporal.PlainDate.from('2024-03-11');
const isEarlier = a < b;
console.log(isEarlier);
