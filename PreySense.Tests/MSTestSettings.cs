// Serialize test execution so shared settings/fan-curve files, WPF STA threads, and ThreadPool-heavy
// worker tests do not race or starve on low-core CI runners.
[assembly: DoNotParallelize]
