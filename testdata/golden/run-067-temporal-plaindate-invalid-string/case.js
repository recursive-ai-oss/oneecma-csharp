const input = { due: '2024-13-45', amount: 40 };
const due = Temporal.PlainDate.from(input.due);
console.log(due.year);
