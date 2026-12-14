using Xunit;

// Most tests replace PATH, HOME and XDG_* for the process. Running them in
// parallel would make those globals race, so the whole assembly is serial.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
