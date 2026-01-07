using Microsoft.Win32;            // Biblioteca necesara pentru a deschide fereastra de selectie fisiere (OpenFileDialog)
using System;
using System.Collections.Concurrent; // [Laborator 12] Necesar pentru BlockingCollection
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;                  // Biblioteca necesara pentru citirea fisierelor de pe disc (StreamReader)
using System.Linq;
using System.Text;
using System.Threading;           // Biblioteca necesara pentru lucrul cu Thread-uri
using System.Threading.Tasks;     // Biblioteca necesara pentru Task, async si await
using System.Windows;

namespace WpfAppThreadAffinity
{
    // Clasa principala care controleaza fereastra aplicatiei
    public partial class MainWindow : Window
    {
        // Obiectul care ne ajuta sa trimitem semnal de oprire (cancel) catre procesele lungi
        private CancellationTokenSource _cts;

        // Constructorul ferestrei - se apeleaza cand porneste aplicatia
        public MainWindow()
        {
            InitializeComponent();
        }

        // SECTIUNE: LOGICA DE PROCESARE (SIMULARE MUNCA GREA PE PROCESOR)
        // Aceasta metoda face criptarea matematica si simuleaza o operatie care dureaza mult
        private string CripteazaText(string text, CancellationToken token)
        {
            // Verificare anulare
            if (token != CancellationToken.None) token.ThrowIfCancellationRequested();

            StringBuilder textCriptat = new StringBuilder();
            Random rand = new Random();

            for (int i = 0; i < text.Length; i++)
            {
                if (token != CancellationToken.None) token.ThrowIfCancellationRequested();

                // 1. Generam o cheie aleatorie intre 1 si 255
                char key = (char)rand.Next(1, 255);

                // 2. Criptam caracterul original folosind XOR cu cheia
                char caracterCriptat = (char)(text[i] ^ key);

                // 3. Scriem in rezultat: Caracterul Criptat + Cheia folosita
                // Astfel, la decriptare vom sti cu ce cheie sa deblocam caracterul
                textCriptat.Append(caracterCriptat);
                textCriptat.Append(key);

                // Intarziere pentru simulare munca (Pipeline)
                Thread.Sleep(2);
            }
            return textCriptat.ToString();
        }

        // Aceasta metoda face operatia inversa (decriptare) si simuleaza tot o sarcina grea
        private string DecripteazaText(string text, CancellationToken token)
        {
            if (token != CancellationToken.None) token.ThrowIfCancellationRequested();

            StringBuilder textDecriptat = new StringBuilder();

            // Parcurgem textul din 2 in 2, pentru ca am salvat [CaracterCriptat][Cheie]
            for (int i = 0; i < text.Length - 1; i += 2)
            {
                if (token != CancellationToken.None) token.ThrowIfCancellationRequested();

                // 1. Citim caracterul criptat
                char caracterCriptat = text[i];

                // 2. Citim cheia (care este urmatorul caracter)
                char key = text[i + 1];

                // 3. Aplicam XOR din nou pentru a obtine originalul
                // (Matematica: A ^ B ^ B = A)
                char original = (char)(caracterCriptat ^ key);

                textDecriptat.Append(original);

                // Intarziere simulata
                Thread.Sleep(2);
            }

            // Adaugam prefixul doar pentru a vedea clar in fisier
            return "[Decriptat]: " + textDecriptat.ToString();
        }

        // Metoda ajutatoare care imparte un text mare in linii separate
        private string[] PregatesteLinii(string input)
        {
            var linii = input.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            if (linii.Length == 0 && !string.IsNullOrWhiteSpace(input))
                return new[] { input };
            return linii;
        }

        // SECTIUNE: LABORATOR 12 - IMPLEMENTARE PIPELINE (PRODUCATOR/CONSUMATOR)

        // [Laborator 12] Cerinta: Implementarea proiectului va utiliza varianta bazata pe modelul pipeline
        // Se utilizeaza BlockingCollection pentru a transfera date intre faze

        private void BtnLab12_Pipeline_Click(object sender, RoutedEventArgs e)
        {
            // 1. Selectare fisier initial
            OpenFileDialog openFileDialog = new OpenFileDialog();
            if (openFileDialog.ShowDialog() != true) return;

            string fisierIntrare = openFileDialog.FileName;
            // Generam numele fisierelor de iesire pe baza celui de intrare
            string director = Path.GetDirectoryName(fisierIntrare);
            string numeFisier = Path.GetFileNameWithoutExtension(fisierIntrare);
            string extensie = Path.GetExtension(fisierIntrare);

            string fisierCriptat = Path.Combine(director, numeFisier + "_criptat" + extensie);
            string fisierDecriptat = Path.Combine(director, numeFisier + "_decriptat" + extensie);

            txtOutput.Text = "Se porneste Pipeline-ul...\n";
            txtOutput.Text += "Fisier intrare: " + fisierIntrare + "\n";
            txtOutput.Text += "Fisier criptat: " + fisierCriptat + "\n";
            txtOutput.Text += "Fisier decriptat: " + fisierDecriptat + "\n";

            ToggleButtons(false);

            if (_cts != null) _cts.Dispose();
            _cts = new CancellationTokenSource();
            var token = _cts.Token;

            // [Laborator 12] Se vor utiliza 2 buffer-e de tipul BlockingCollection
            // Limitam capacitatea la 100 de elemente pentru a forta blocarea producatorului daca consumatorul e lent
            BlockingCollection<string> buffer_init = new BlockingCollection<string>(100);
            BlockingCollection<string> buffer_criptat = new BlockingCollection<string>(100);

            Stopwatch sw = Stopwatch.StartNew();

            // [Laborator 12] Creati pentru fiecare faza cate un task (utilizand TaskFactory)
            // [Laborator 12] Utilizati optiunea TaskCreationOptions.LongRunning
            var taskFactory = new TaskFactory(token);

            // Lansam Faza 1: Citire
            var t1 = taskFactory.StartNew(() =>
                Faza1_Citire(buffer_init, fisierIntrare, token),
                TaskCreationOptions.LongRunning);

            // Lansam Faza 2: Criptare si Scriere
            var t2 = taskFactory.StartNew(() =>
                Faza2_Procesare(buffer_init, buffer_criptat, fisierCriptat, token),
                TaskCreationOptions.LongRunning);

            // Lansam Faza 3: Decriptare si Verificare
            var t3 = taskFactory.StartNew(() =>
                Faza3_Verificare(buffer_criptat, fisierDecriptat, token),
                TaskCreationOptions.LongRunning);

            // Asteptam ca toate task-urile sa se termine fara a bloca UI-ul (folosind ContinueWith sau await)
            Task.WhenAll(t1, t2, t3).ContinueWith(t =>
            {
                sw.Stop();
                // Revenim pe thread-ul de UI pentru a actualiza interfata
                Dispatcher.Invoke(() =>
                {
                    if (t.IsFaulted)
                    {
                        txtOutput.Text += "\nEroare in pipeline: " + t.Exception.InnerException.Message;
                    }
                    else
                    {
                        txtOutput.Text += "\nPIPELINE FINALIZAT CU SUCCES!";
                    }
                    txtTimp.Text = sw.ElapsedMilliseconds + " ms";
                    ToggleButtons(true);
                });
            });
        }

        // [Laborator 12] Faza 1 - Citire fisier initial si incarcare in buffer_init
        private void Faza1_Citire(BlockingCollection<string> outputBuffer, string caleFisier, CancellationToken token)
        {
            try
            {
                // [Laborator 12] Utilizare StreamReader
                using (StreamReader reader = new StreamReader(caleFisier))
                {
                    string linie;
                    while ((linie = reader.ReadLine()) != null)
                    {
                        if (token.IsCancellationRequested) break;

                        // Adaugam linia in buffer, Daca buffer-ul e plin, executia se blocheaza aici
                        outputBuffer.Add(linie);
                    }
                }
            }
            catch (Exception ex)
            {
                Dispatcher.Invoke(() => txtOutput.Text += $"\nEroare Faza 1: {ex.Message}");
            }
            finally
            {
                // [Laborator 12] Semnalam ca am terminat de adaugat in acest buffer
                outputBuffer.CompleteAdding();
                Dispatcher.Invoke(() => txtOutput.Text += "\n[Faza 1] Citire finalizata.");
            }
        }

        // [Laborator 12] Faza 2 - Citire din buffer_init, criptare, scriere in fisier si adaugare in buffer_criptat
        private void Faza2_Procesare(BlockingCollection<string> inputBuffer, BlockingCollection<string> outputBuffer, string caleFisierIesire, CancellationToken token)
        {
            try
            {
                // [Laborator 12] Utilizare StreamWriter
                using (StreamWriter writer = new StreamWriter(caleFisierIesire))
                {
                    // [Laborator 12] Utilizare GetConsumingEnumerable pentru a extrage elemente
                    // Aceasta bucla ruleaza pana cand buffer-ul este gol SI s-a apelat CompleteAdding pe el
                    foreach (string linie in inputBuffer.GetConsumingEnumerable())
                    {
                        if (token.IsCancellationRequested) break;

                        // Procesare (Criptare)
                        string linieCriptata = CripteazaText(linie, token);

                        // Scriere in fisierul criptat
                        writer.WriteLine(linieCriptata);

                        // Adaugare in urmatorul buffer pentru faza 3
                        outputBuffer.Add(linieCriptata);
                    }
                }
            }
            catch (Exception ex)
            {
                Dispatcher.Invoke(() => txtOutput.Text += $"\nEroare Faza 2: {ex.Message}");
            }
            finally
            {
                // [Laborator 12] Semnalam finalul producerii pentru buffer-ul criptat
                outputBuffer.CompleteAdding();
                Dispatcher.Invoke(() => txtOutput.Text += "\n[Faza 2] Criptare si scriere finalizata.");
            }
        }

        // [Laborator 12] Faza 3 - Citire din buffer_criptat, decriptare si scriere rezultat
        private void Faza3_Verificare(BlockingCollection<string> inputBuffer, string caleFisierIesire, CancellationToken token)
        {
            try
            {
                using (StreamWriter writer = new StreamWriter(caleFisierIesire))
                {
                    // Extragem elementele pe masura ce sunt produse de Faza 2
                    foreach (string linieCriptata in inputBuffer.GetConsumingEnumerable())
                    {
                        if (token.IsCancellationRequested) break;

                        // Procesare (Decriptare pentru verificare)
                        string linieDecriptata = DecripteazaText(linieCriptata, token);

                        // Scriere in fisierul final
                        writer.WriteLine(linieDecriptata);
                    }
                }
            }
            catch (Exception ex)
            {
                Dispatcher.Invoke(() => txtOutput.Text += $"\nEroare Faza 3: {ex.Message}");
            }
            finally
            {
                Dispatcher.Invoke(() => txtOutput.Text += "\n[Faza 3] Decriptare finalizata.");
            }
        }


        // SECTIUNE: AJUTOARE PENTRU INTERFATA GRAFICA (UI)
        // Activeaza sau dezactiveaza butoanele pentru a preveni apasarea multipla
        private void ToggleButtons(bool enabled)
        {
            btnParallel.IsEnabled = enabled;
            btnThread.IsEnabled = enabled;
            btnExecuta.IsEnabled = enabled;
            btnAsync.IsEnabled = enabled;
            btnAsyncFull.IsEnabled = enabled;
            btnLab11Cript.IsEnabled = enabled;
            btnLab11Decript.IsEnabled = enabled;
            // Daca ai adaugat butonul in XAML, asigura-te ca are numele btnLab12
            if (this.FindName("btnLab12") != null)
                ((System.Windows.Controls.Button)this.FindName("btnLab12")).IsEnabled = enabled;
        }

        // Butonul de Cancel - opreste orice operatie curenta
        private void BtnCancel_Click(object sender, RoutedEventArgs e)
        {
            if (_cts != null) _cts.Cancel();
        }

        // SECTIUNE: METODE ASINCRONE (Helpers)

        public Task<string> CriptareAsync(string text, CancellationToken ct)
        {
            return Task.Run(() => CripteazaText(text, ct), ct);
        }

        public Task<string> DecriptareAsync(string text, CancellationToken ct)
        {
            return Task.Run(() => DecripteazaText(text, ct), ct);
        }

        // SECTIUNE: LABORATOR 11 - IMPLEMENTARE CU FISIERE SI ASYNC/AWAIT (COD EXISTENT)

        private async Task<string> CitesteFisierAsync()
        {
            OpenFileDialog openFileDialog = new OpenFileDialog();
            if (openFileDialog.ShowDialog() == true)
            {
                using (StreamReader reader = new StreamReader(openFileDialog.FileName))
                {
                    return await reader.ReadToEndAsync();
                }
            }
            return null;
        }

        private async void ProceseazaFisierLab11(bool esteCriptare)
        {
            txtOutput.Text = "Se asteapta selectarea fisierului...";
            txtTimp.Text = "";
            ToggleButtons(false);

            if (_cts != null) _cts.Dispose();
            _cts = new CancellationTokenSource();
            CancellationToken token = _cts.Token;
            Stopwatch sw = new Stopwatch();

            try
            {
                string continutFisier = await CitesteFisierAsync();

                if (string.IsNullOrEmpty(continutFisier))
                {
                    txtOutput.Text = "Nu s-a selectat niciun fisier sau fisierul este gol.";
                    ToggleButtons(true);
                    return;
                }

                txtInput.Text = continutFisier;
                txtOutput.Text = "Incepe procesarea asincrona...";
                sw.Start();

                string[] linii = PregatesteLinii(continutFisier);

                foreach (string linie in linii)
                {
                    if (token.IsCancellationRequested) break;

                    string rezultatLinie = "";
                    if (esteCriptare)
                        rezultatLinie = await CriptareAsync(linie, token);
                    else
                        rezultatLinie = await DecriptareAsync(linie, token);

                    txtOutput.Text += Environment.NewLine + rezultatLinie;
                }
            }
            catch (OperationCanceledException)
            {
                txtOutput.Text += Environment.NewLine + "OPERATIE ANULATA DE UTILIZATOR";
            }
            catch (Exception ex)
            {
                MessageBox.Show("Eroare: " + ex.Message);
            }
            finally
            {
                sw.Stop();
                txtTimp.Text = sw.ElapsedMilliseconds + " ms";
                ToggleButtons(true);
            }
        }

        private void BtnLab11_Criptare_Click(object sender, RoutedEventArgs e)
        {
            ProceseazaFisierLab11(true);
        }

        private void BtnLab11_Decriptare_Click(object sender, RoutedEventArgs e)
        {
            ProceseazaFisierLab11(false);
        }


        // SECTIUNE: COD VECHI (BUTOANE DEMO)

        private async void BtnAsync_Click(object sender, RoutedEventArgs e)
        {
            txtOutput.Text = "Procesare Asincrona (Linie cu Linie)...";
            txtTimp.Text = "";
            ToggleButtons(false);

            if (_cts != null) _cts.Dispose();
            _cts = new CancellationTokenSource();

            Stopwatch sw = Stopwatch.StartNew();
            try
            {
                var linii = PregatesteLinii(txtInput.Text);
                foreach (var linie in linii)
                {
                    if (_cts.Token.IsCancellationRequested) break;
                    string rezultat = await CriptareAsync(linie, _cts.Token);
                    txtOutput.Text += Environment.NewLine + rezultat;
                }
            }
            catch (Exception ex) { txtOutput.Text += "\nEroare: " + ex.Message; }
            finally
            {
                sw.Stop();
                txtTimp.Text = sw.ElapsedMilliseconds + " ms";
                ToggleButtons(true);
            }
        }

        private async void BtnAsyncFullText_Click(object sender, RoutedEventArgs e)
        {
            txtOutput.Text = "Procesare Text Complet Asincron...";
            ToggleButtons(false);

            if (_cts != null) _cts.Dispose();
            _cts = new CancellationTokenSource();

            Stopwatch sw = Stopwatch.StartNew();
            try
            {
                string rez = await CriptareAsync(txtInput.Text, _cts.Token);
                txtOutput.Text = rez;
            }
            catch (Exception ex) { txtOutput.Text += "\nEroare: " + ex.Message; }
            finally { sw.Stop(); txtTimp.Text = sw.ElapsedMilliseconds + " ms"; ToggleButtons(true); }
        }

        private void BtnExecuta_Click(object sender, RoutedEventArgs e)
        {
            Stopwatch sw = Stopwatch.StartNew();
            txtOutput.Text = CripteazaText(txtInput.Text, CancellationToken.None);
            sw.Stop();
            txtTimp.Text = sw.ElapsedMilliseconds + " ms";
        }

        private void BtnParallel_Click(object sender, RoutedEventArgs e)
        {
            ToggleButtons(false);
            if (_cts != null) _cts.Dispose();
            _cts = new CancellationTokenSource();
            var token = _cts.Token;

            string[] linii = PregatesteLinii(txtInput.Text);
            Stopwatch sw = Stopwatch.StartNew();

            Task.Run(() => {
                try
                {
                    var rez = linii.AsParallel()
                                   .AsOrdered()
                                   .WithCancellation(token)
                                   .Select(l => CripteazaText(l, token))
                                   .ToList();

                    Dispatcher.Invoke(() => {
                        txtOutput.Text = string.Join(Environment.NewLine, rez);
                        sw.Stop();
                        txtTimp.Text = sw.ElapsedMilliseconds + " ms";
                        ToggleButtons(true);
                    });
                }
                catch
                {
                    Dispatcher.Invoke(() => {
                        txtOutput.Text = "Anulat";
                        ToggleButtons(true);
                    });
                }
            });
        }

        private void BtnThread_Click(object sender, RoutedEventArgs e)
        {
            ToggleButtons(false);
            if (_cts != null) _cts.Dispose();
            _cts = new CancellationTokenSource();

            var context = TaskScheduler.FromCurrentSynchronizationContext();
            List<Task<string>> tasks = new List<Task<string>>();
            string[] linii = PregatesteLinii(txtInput.Text);
            Stopwatch sw = Stopwatch.StartNew();

            foreach (var l in linii)
            {
                var t = Task.Run(() => CripteazaText(l, _cts.Token), _cts.Token);
                tasks.Add(t);
                t.ContinueWith(ant => txtOutput.Text += ant.Result + "\n", context);
            }

            Task.Factory.ContinueWhenAll(tasks.ToArray(), _ => {
                sw.Stop();
                txtTimp.Text = sw.ElapsedMilliseconds + " ms";
                ToggleButtons(true);
            }, CancellationToken.None, TaskContinuationOptions.None, context);
        }
    }
}