#!/bin/sh
# Regenera la portada del documento del proyecto que se muestra en el tótem del acceso.
# Después, en Unity: Consultorio Seguro → Colocar identidad institucional en el acceso.
set -e
cd "$(dirname "$0")/../../docs/definicion-proyecto"
typst compile definicion-proyecto.typ --pages 1 --format png --ppi 200 \
  "../../consultorio-seguro/Assets/ConsultorioSeguro/Carteles/Portada del proyecto.png"
echo "Portada exportada."
