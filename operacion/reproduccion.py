"""Archivos de evaluación que se pueden volver a abrir en SUMO-GUI local."""

import os
import subprocess
from pathlib import Path


CORRIDAS = {
    'fijo': ('base', 'plan-fijo.sumocfg'),
    'propuesta': ('candidato', 'propuesta.sumocfg'),
}


def carpeta_propuesta(id_plan):
    instalacion = Path(os.environ.get('CYSA_INSTALACION_DIR', Path(__file__).resolve().parents[1]))
    return instalacion / 'infra/runtime/control/sumo-propuestas' / id_plan.hex


def conservar_corridas(temporal, destino):
    preparado = temporal / 'reproduccion'
    preparado.mkdir()
    for caso, (origen, nombre_config) in CORRIDAS.items():
        escenario = preparado / caso
        (temporal / origen / 'escenario').rename(escenario)
        (escenario / 'base.sumocfg').rename(escenario / nombre_config)
    preparado.rename(destino)


def config_reproduccion(id_plan, caso):
    return carpeta_propuesta(id_plan) / caso / CORRIDAS[caso][1]


def abrir_sumo(config, semilla):
    from sumo_base import binary

    return subprocess.Popen(
        [binary('sumo-gui'), '-c', str(config.resolve()), '--seed', str(semilla),
         '--delay', '65', '--window-size', '1100,750', '--tripinfo-output', os.devnull],
        cwd=config.parent, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL,
    )
