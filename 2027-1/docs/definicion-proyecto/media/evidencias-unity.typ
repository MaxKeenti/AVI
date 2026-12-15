#pagebreak()
=== Capturas reales de Unity

#show figure.caption: set par(leading: 0.5em)

Las capturas se tomaron el 5 de octubre de 2026, antes de las mejoras de noviembre y diciembre, por lo que todavía no muestran los botes de pedal, los pacientes en los sillones ni a Clara en la recepción. La distribución de la clínica no cambió desde entonces, así que siguen siendo válidas para ubicar cada espacio. El mapa de la @mapa-clinica, en cambio, se renderizó el 14 de diciembre de 2026 y ya muestra estos elementos.

#figure(
  image("unity-01-exterior.png", width: 88%),
  caption: [Exterior. Cámara a 1,65 m dirigida hacia la torre; clínica en planta baja y contexto urbano.],
)

#figure(
  image("unity-03-recepcion.png", width: 88%),
  caption: [Recepción. Mostrador de registro y acceso al pasillo, vistos a 1,65 m.],
)

#pagebreak()
#figure(
  image("unity-09-procedimientos.png", width: 88%),
  caption: [Sala 04. Sillón, lámpara, charola, estaciones y recipientes desde la entrada, a 1,65 m.],
)

#figure(
  image("unity-12-corte-superior.png", width: 88%),
  caption: [Corte superior. Cámara elevada, con techos y torre ocultos para mostrar la distribución.],
)

#pagebreak()

// --- Mapa de la clínica ---
// mapa-clinica.jpg: corte superior renderizado el 14 de diciembre de 2026 con la cámara de
// ClinicBuilder.Views (3600 × 2250), recortado a x 720–2880, y 220–1900.
// Marcadores dibujados en Typst: centros de cada espacio (ClinicBuilder) proyectados
// con la cámara de la captura, en porcentaje del recorte.
#let mapa-ancho = 15.5cm
#let mapa-escala = mapa-ancho / 1080
#let tinta = rgb("#263630")
#let salvia = rgb("#406354")
#let gris = rgb("#7d8a84")

#let marca(t, color, redonda: false, tam: 0.72cm, borde: true) = box(
  width: tam,
  height: tam,
  fill: color,
  radius: if redonda { 50% } else { 0pt },
  stroke: if borde { 1.5pt + white } else { none },
  align(center + horizon, text(size: tam * 0.42, fill: white, weight: "bold", t)),
)

#let pines = (
  ("A", 77.6, 85.2, tinta, true),
  ("B", 77.3, 62.0, tinta, true),
  ("C", 60.0, 84.2, tinta, true),
  ("D", 55.4, 68.0, tinta, true),
  ("01", 41.2, 60.6, salvia, false),
  ("02", 62.6, 45.7, salvia, false),
  ("03", 29.9, 47.7, salvia, false),
  ("04", 45.0, 30.5, salvia, false),
  ("05", 21.0, 30.0, salvia, false),
  ("06", 39.9, 20.0, gris, false),
)

#let entrada(t, color, redonda, nombre, detalle) = grid(
  columns: (0.62cm, 1fr),
  column-gutter: 0.25cm,
  marca(t, color, redonda: redonda, tam: 0.52cm, borde: false),
  [#text(size: 9.5pt)[*#nombre*] \ #text(size: 8.5pt, weight: "regular", detalle)],
)

Para ubicar de un vistazo lo que hay en cada espacio, la @mapa-clinica marca sobre el corte superior la llegada (letras) y las salas (números).

#block(breakable: false)[
  #figure(
    block(width: mapa-ancho, height: 840 * mapa-escala)[
      #place(top + left, image("mapa-clinica.jpg", width: mapa-ancho))
      #for (t, x, y, color, redonda) in pines {
        place(
          top + left,
          dx: x / 100 * mapa-ancho - 0.36cm,
          dy: y / 100 * 840 * mapa-escala - 0.36cm,
          marca(t, color, redonda: redonda),
        )
      }
    ],
    caption: [Mapa de la clínica: corte superior renderizado en Unity el 14 de diciembre de 2026. Los marcadores se agregan en este documento.],
  ) <mapa-clinica>

  #set par(justify: false, leading: 0.45em)
  #grid(
    columns: (1fr, 1fr),
    column-gutter: 0.8cm,
    row-gutter: 0.32cm,
    entrada("A", tinta, true, [Entrada], [Acceso desde la banqueta, bajo la marquesina.]),
    entrada("01", salvia, false, [Clasificación], [Charola con residuos por separar.]),
    entrada("B", tinta, true, [Recepción · Clara], [Saluda al usuario y responde por voz (Convai).]),
    entrada("02", salvia, false, [Esterilización], [Autoclave con ciclo y área de reprocesamiento.]),
    entrada("C", tinta, true, [Sala de espera], [Sillones e información al paciente.]),
    entrada("03", salvia, false, [Materiales], [Gabinete estéril y repisa de insumos.]),
    entrada("D", tinta, true, [Directorio], [Las cinco acciones de simulación, junto al pasillo.]),
    entrada("04", salvia, false, [Procedimientos], [Sillón con paciente y lámpara operatoria.]),
    entrada("06", gris, false, [Personal], [Descanso y almacenamiento limpio, sin acción de simulación.]),
    entrada("05", salvia, false, [Radiografía], [Sillón con paciente y brazo de rayos X.]),
  )

  #v(0.2cm)
  #text(size: 9pt, weight: "regular")[*En cada sala:* manual de controles, dispensador de guantes, botes de pedal y contenedor de punzocortantes.]
]

#pagebreak()
